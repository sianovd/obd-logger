using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <param name="Id">The same trouble has the same one in every drive.</param>
/// <param name="Title">Short enough to be spoken aloud.</param>
/// <param name="Urgent">The owner should act now, not after the drive.</param>
public sealed record Alert(TimeSpan At, string Id, string Title, string Text, bool Urgent);

/// <summary>
/// Notices during a drive that the car behaves strangely. Each trouble is told once a drive. The limits lie well
/// outside everything the owner's recorded drives contain, because a warning that cries wolf stops being read.
/// </summary>
public sealed class DriveAlerts
{
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>Radiator fans start around 100 °C, so up to there a hot engine in a jam is normal.</summary>
    const double Hot = 110;
    /// <summary>A thermostat that closes brings the engine over this within minutes.</summary>
    const double Warm = 70;
    /// <summary>A full battery at rest has more, so with the engine running nothing charges it. The least exact adapter shows 0.6 V less than there is.</summary>
    const double NotCharging = 12.4, Overcharging = 15.2;
    /// <summary>Around this correction control units themselves store a mixture fault.</summary>
    const double Trim = 25;
    const double NearlyStalled = 550, Recovered = 700;
    const int MisfiresAMinute = 4;

    readonly HashSet<string> raised = [];
    readonly List<Alert> alerts = [];
    readonly Queue<(TimeSpan At, int Count)> misfires = new();
    readonly Queue<TimeSpan> dips = new();
    readonly Dictionary<string, TimeSpan> since = [];
    HashSet<string>? known;
    readonly HashSet<string> lasting = [];
    double rpm, speed, shortTrim, longTrim, loop;
    TimeSpan? started, ranLast, movedLast;
    bool low;
    double topCoolant;
    bool coolantRead;

    public IReadOnlyList<Alert> All { get { lock (alerts) return [.. alerts]; } }
    public event Action<Alert>? Raised;

    /// <summary>Codes and failed self-tests the unit holds now; what is among them is not news in the next drive.</summary>
    public IReadOnlyCollection<string> Lasting => lasting;
    public void Known(IEnumerable<string>? before)
    {
        known = before is null ? null : [.. before];
        // Not every drive has an idling warm engine; until one does, what was found stands.
        if (known?.Contains(IdleVacuum.Trouble) == true) lasting.Add(IdleVacuum.Trouble);
    }

    /// <summary>The engine sucks less than in its first drives, and not only today. Told once until it gets better.</summary>
    public void Vacuum(TimeSpan at, IdleVacuum now, VacuumHistory before)
    {
        (double Normal, double Now)? Worse(double? value, IReadOnlyList<double> drives) => value is { } v ? IdleVacuum.Weakened([.. drives, v]) : null;
        if (now.Petrol is null && now.Gas is null) return;
        if ((Worse(now.Petrol, before.Petrol) ?? Worse(now.Gas, before.Gas)) is { } weak)
            Standing(at, IdleVacuum.Trouble, "Motor hůř saje než dřív", IdleVacuum.Advice(weak));
        else lasting.Remove(IdleVacuum.Trouble);
    }

    public void Value(string name, TimeSpan at, double value)
    {
        switch (name)
        {
            case "otacky": Turns(at, value); break;
            case "rychlost":
                speed = value;
                if (value > 0) movedLast = at;
                break;
            case "chladivo":
                (coolantRead, topCoolant) = (true, Math.Max(topCoolant, value));
                if (Lasts("horky", at, value >= Hot, TimeSpan.FromSeconds(4)))
                    Raise(at, "horky", "Motor se přehřívá", $"Motor má {value:0} °C, běžně kolem 85 °C. Zastav, jakmile to půjde bezpečně, a vypni motor. Víčko chlazení za horka neotvírej.", true);
                break;
            case "napeti_adapteru":
                var runs = started is { } s && at - s > Minute && rpm > 1000;
                if (Lasts("nedobiji", at, runs && value < NotCharging, TimeSpan.FromSeconds(40)))
                    Raise(at, "nedobiji", "Baterie se nedobíjí", $"Za jízdy je napětí jen {value.ToString("0.0", Czech)} V. Může to být alternátor nebo jeho řemen. Motor nevypínej, dokud nebudeš v cíli nebo v servisu.", true);
                if (Lasts("prebiji", at, runs && value > Overcharging, TimeSpan.FromSeconds(20)))
                    Raise(at, "prebiji", "Napětí je moc vysoké", $"Za jízdy je napětí {value.ToString("0.0", Czech)} V. Regulátor alternátoru může být vadný.", true);
                break;
            case "korekce_kratka": shortTrim = value; Mixture(at); break;
            case "korekce_dlouha": longTrim = value; break;
            case "stav_regulace": loop = value; break;
            case "nouzovy_rezim":
                if (value == 1 && rpm > 0) Raise(at, "nouzovy_rezim", "Nouzový režim motoru", "Řídicí jednotka hlásí nouzový režim, motor může mít menší výkon.", true);
                break;
            case "kontrolka_motoru":
                // With the engine standing the unit reports 3, the test of the lamp.
                if (value == 2 && rpm > 0) Raise(at, "kontrolka_blika", "Bliká kontrolka motoru", "Blikání znamená silné vynechávání, které ničí katalyzátor. Uber plyn a jeď zlehka.", true);
                break;
        }
    }

    void Turns(TimeSpan at, double value)
    {
        if (value > 0)
        {
            if (ranLast is not { } before || at - before > TimeSpan.FromSeconds(20)) started = at;
            ranLast = at;
            var settled = at - started!.Value > TimeSpan.FromSeconds(10);
            if (settled && value < NearlyStalled) low = true;
            else if (value > Recovered && low)
            {
                low = false;
                dips.Enqueue(at);
                while (at - dips.Peek() > Minute) dips.Dequeue();
                if (dips.Count >= 2) Raise(at, "skoro_zhasina", "Motor skoro zhasíná", $"Otáčky za minutu {dips.Count}× spadly pod {NearlyStalled:0} a zase se zvedly. Zkontroluj zanesenou klapku, falešný vzduch v sání a svíčky s kabely.", false);
            }
            if (settled && coolantRead && topCoolant < Warm && at - started.Value > TimeSpan.FromMinutes(20) && movedLast is { } moved && at - moved < Minute)
                Raise(at, "studeny", "Motor se neohřál", $"Po 20 minutách jízdy má motor nejvýš {topCoolant:0} °C. Termostat může zůstávat otevřený, nech ho zkontrolovat.", false);
        }
        else
        {
            low = false;
            // Turning the key off silences the unit; a zero while rolling means the engine died by itself.
            if (rpm > 0 && speed > 10 && movedLast is { } m && at - m < TimeSpan.FromSeconds(3))
                Raise(at, "zhasl", "Motor zhasl za jízdy", $"Motor se zastavil při {speed:0} km/h.", true);
        }
        rpm = value;
    }

    void Mixture(TimeSpan at)
    {
        var sum = shortTrim + longTrim;
        // The correction means something only while the front sensor steers the mixture.
        if (Lasts("smes", at, rpm > 0 && loop == 2 && Math.Abs(sum) > Trim, TimeSpan.FromSeconds(20)))
            Raise(at, "smes", sum > 0 ? "Směs je moc chudá" : "Směs je moc bohatá", $"Jednotka už {TimeSpan.FromSeconds(20).TotalSeconds:0} s upravuje palivo o {sum.ToString("+0;-0", Czech)} %. "
                + (sum > 0 ? "Může to být falešný vzduch, netěsný výfuk před sondou nebo málo paliva." : "Může to být moc paliva nebo vadná sonda."), false);
    }

    /// <summary>Misfires while the throttle closes are left out: every drive has some and they say nothing.</summary>
    public void Misfired(Misfire m)
    {
        if (m.Situation == Situation.ThrottleReleased) return;
        misfires.Enqueue((m.At, m.Count));
        while (m.At - misfires.Peek().At > Minute) misfires.Dequeue();
        if (misfires.Sum(x => x.Count) is var count and >= MisfiresAMinute)
            Raise(m.At, "vynechava", "Motor vynechává", $"Za poslední minutu motor vynechal {count}×, a ne při ubrání plynu. Naposledy válec {m.Cylinder}. Jeď zlehka. {Advice.ForCode("P0300")}", true);
    }

    /// <summary>Fault codes the unit holds now. Of those it held before nobody has to be told again.</summary>
    public void Codes(TimeSpan at, IEnumerable<string> stored, IEnumerable<string> waiting)
    {
        // A code first waits and then is stored; it is one trouble.
        List<string> now = [.. stored.Union(waiting)];
        foreach (var code in now) Standing(at, "kod:" + code, $"Nová chyba {code}", Advice.After($"Řídicí jednotka si uložila novou chybu {code}.", Advice.ForCode(code) ?? "Neznám ji, pošli záznam z jízdy k rozboru."));
        lasting.RemoveWhere(l => l.StartsWith("kod:") && !now.Contains(l[4..]));
    }

    /// <summary>The unit's own tests with the limits it gives itself.</summary>
    public void SelfTests(TimeSpan at, JsonArray tests)
    {
        foreach (var test in tests.OfType<JsonObject>())
        {
            var signed = Convert.ToInt32((string)test["jednotka"]!, 16) >= 0x80;
            int Number(string key) => (int)test[key]! is var raw && signed ? (short)raw : raw;
            var (value, low, high) = (Number("hodnota"), Number("minimum"), Number("maximum"));
            var (monitor, id) = ((string)test["monitor"]!, $"test:{test["monitor"]}/{test["test"]}");
            // All zeros stand for a test that has not run.
            if (value == 0 && low == 0 && high == 0 || value >= low && value <= high) { lasting.Remove(id); continue; }
            Standing(at, id, $"Neprošel test: {Tested(monitor)}", Advice.After($"Vlastní test auta ({Tested(monitor)}) vyšel {value}, povoleno je {low} až {high}.", Advice.ForTest(monitor)));
        }
    }

    /// <summary>Names of the monitors as OBD (SAE J1979) numbers them.</summary>
    static string Tested(string monitor) => monitor switch
    {
        "01" => "přední sonda", "02" => "zadní sonda", "21" => "katalyzátor", "41" => "topení přední sondy", "42" => "topení zadní sondy",
        "39" or "3A" or "3B" or "3C" or "3D" => "odvětrání nádrže", "81" => "palivová soustava",
        "A1" => "vynechávání", "A2" or "A3" or "A4" or "A5" => $"vynechávání válce {monitor[1] - '1'}", _ => $"číslo {monitor}",
    };

    void Standing(TimeSpan at, string id, string title, string text)
    {
        var news = lasting.Add(id);
        // The very first reading of a car only learns what is there.
        if (known is null || !news || known.Contains(id)) return;
        Raise(at, id, title, text, false);
    }

    /// <summary>From now on everything not yet seen is news.</summary>
    public void Learned() { known ??= [.. lasting]; WasRead = true; }

    /// <summary>False when the drive was too short to find out what the unit holds.</summary>
    public bool WasRead { get; private set; }

    bool Lasts(string what, TimeSpan at, bool holds, TimeSpan limit)
    {
        if (!holds) { since.Remove(what); return false; }
        return at - (since.TryGetValue(what, out var from) ? from : since[what] = at) >= limit;
    }

    void Raise(TimeSpan at, string id, string title, string text, bool urgent)
    {
        if (!raised.Add(id)) return;
        var alert = new Alert(at, id, title, text, urgent);
        lock (alerts) alerts.Add(alert);
        Raised?.Invoke(alert);
    }

    public JsonArray ToJson() => new([.. All.Select(a => (JsonNode)new JsonObject
    {
        ["cas_s"] = Math.Round(a.At.TotalSeconds, 1), ["co"] = a.Id, ["nadpis"] = a.Title, ["text"] = a.Text, ["hned"] = a.Urgent,
    })]);

    public static List<Alert> FromJson(JsonNode? saved) => saved is not JsonArray all ? [] :
        [.. all.OfType<JsonObject>().Select(a => new Alert(TimeSpan.FromSeconds((double)a["cas_s"]!), (string)a["co"]!, (string)a["nadpis"]!, (string)a["text"]!, (bool)a["hned"]!))];
}
