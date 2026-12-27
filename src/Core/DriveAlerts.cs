using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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
            Standing(OfVacuum(at, weak));
        else lasting.Remove(IdleVacuum.Trouble);
    }

    static Alert OfVacuum(TimeSpan at, (double Normal, double Now) weak) => new(at, IdleVacuum.Trouble, Say.It("The engine sucks less than before"), IdleVacuum.Advice(weak), false);

    public void Value(string name, TimeSpan at, double value)
    {
        switch (name)
        {
            case "engine_speed": Turns(at, value); break;
            case "speed":
                speed = value;
                if (value > 0) movedLast = at;
                break;
            case "coolant":
                (coolantRead, topCoolant) = (true, Math.Max(topCoolant, value));
                if (Lasts("hot", at, value >= Hot, TimeSpan.FromSeconds(4)))
                    Raise(at, "hot", Say.It("The engine is overheating"), Say.With($"The engine has {value:0} °C, usually it is around 85 °C. Stop as soon as it is safe and switch the engine off. Do not open the coolant cap while it is hot."), true);
                break;
            case "adapter_voltage":
                var runs = started is { } s && at - s > Minute && rpm > 1000;
                if (Lasts("not_charging", at, runs && value < NotCharging, TimeSpan.FromSeconds(40)))
                    Raise(at, "not_charging", Say.It("The battery is not charging"), Say.With($"While driving the voltage is only {value.ToString("0.0", Say.Culture)} V. It may be the alternator or its belt. Do not switch the engine off until you are home or at a garage."), true);
                if (Lasts("overcharging", at, runs && value > Overcharging, TimeSpan.FromSeconds(20)))
                    Raise(at, "overcharging", Say.It("The voltage is too high"), Say.With($"While driving the voltage is {value.ToString("0.0", Say.Culture)} V. The regulator of the alternator may be faulty."), true);
                break;
            case "short_trim": shortTrim = value; Mixture(at); break;
            case "long_trim": longTrim = value; break;
            case "loop_state": loop = value; break;
            case "emergency_mode":
                if (value == 1 && rpm > 0) Raise(at, "emergency_mode", Say.It("Engine emergency mode"), Say.It("The control unit reports emergency mode, the engine may have less power."), true);
                break;
            case "engine_lamp":
                // With the engine standing the unit reports 3, the test of the lamp.
                if (value == 2 && rpm > 0) Raise(at, "lamp_blinking", Say.It("The engine lamp is blinking"), Say.It("Blinking means heavy misfires, which destroy the catalyst. Ease off the throttle and drive gently."), true);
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
                if (dips.Count >= 2) Raise(at, "nearly_stalls", Say.It("The engine nearly stalls"), Say.With($"Within a minute the engine speed fell {dips.Count}× below {NearlyStalled:0} and rose again. Check for a dirty throttle, false air in the intake and the spark plugs with their leads."), false);
            }
            if (settled && coolantRead && topCoolant < Warm && at - started.Value > TimeSpan.FromMinutes(20) && movedLast is { } moved && at - moved < Minute)
                Raise(at, "stays_cold", Say.It("The engine did not warm up"), Say.With($"After 20 minutes of driving the engine has at most {topCoolant:0} °C. The thermostat may be staying open, have it checked."), false);
        }
        else
        {
            low = false;
            // Turning the key off silences the unit; a zero while rolling means the engine died by itself.
            if (rpm > 0 && speed > 10 && movedLast is { } m && at - m < TimeSpan.FromSeconds(3))
                Raise(at, "died", Say.It("The engine died while driving"), Say.With($"The engine stopped at {speed:0} km/h."), true);
        }
        rpm = value;
    }

    void Mixture(TimeSpan at)
    {
        var sum = shortTrim + longTrim;
        // The correction means something only while the front sensor steers the mixture.
        if (Lasts("mixture", at, rpm > 0 && loop == 2 && Math.Abs(sum) > Trim, TimeSpan.FromSeconds(20)))
            Raise(at, "mixture", sum > 0 ? Say.It("The mixture is too lean") : Say.It("The mixture is too rich"), Say.With($"For {TimeSpan.FromSeconds(20).TotalSeconds:0} s the control unit has been correcting the fuel by {sum.ToString("+0;-0", Say.Culture)} %. ")
                + (sum > 0 ? Say.It("It may be false air, an exhaust leak before the sensor or too little fuel.") : Say.It("It may be too much fuel or a faulty sensor.")), false);
    }

    /// <summary>Misfires while the throttle closes are left out: every drive has some and they say nothing.</summary>
    public void Misfired(Misfire m)
    {
        if (m.Situation == Situation.ThrottleReleased) return;
        misfires.Enqueue((m.At, m.Count));
        while (m.At - misfires.Peek().At > Minute) misfires.Dequeue();
        if (misfires.Sum(x => x.Count) is var count and >= MisfiresAMinute)
            Raise(m.At, "misfiring", Say.It("The engine misfires"), Say.With($"In the last minute the engine misfired {count}×, and not on a closing throttle. Last in cylinder {m.Cylinder}. Drive gently. {Advice.ForCode("P0300")}"), true);
    }

    /// <summary>Fault codes the unit holds now. Of those it held before nobody has to be told again.</summary>
    public void Codes(TimeSpan at, IEnumerable<string> stored, IEnumerable<string> waiting)
    {
        // A code first waits and then is stored; it is one trouble.
        List<string> now = [.. stored.Union(waiting)];
        foreach (var code in now) Standing(OfCode(at, code));
        lasting.RemoveWhere(l => l.StartsWith("code:") && !now.Contains(l["code:".Length..]));
    }

    static Alert OfCode(TimeSpan at, string code) => new(at, "code:" + code, Say.With($"New fault {code}"),
        Advice.After(Say.With($"The control unit has stored a new fault {code}."), Advice.ForCode(code) ?? Say.It("It is not known here, send the recording of the drive for analysis.")), false);

    /// <summary>The unit's own tests with the limits it gives itself.</summary>
    public void SelfTests(TimeSpan at, JsonArray tests)
    {
        foreach (var test in tests.OfType<JsonObject>())
            if (OfTest(at, test) is { } failed) Standing(failed); else lasting.Remove(IdOf(test));
    }

    static string IdOf(JsonObject test) => $"test:{test["monitor"]}/{test["test"]}";

    /// <summary>Null when the test passed.</summary>
    static Alert? OfTest(TimeSpan at, JsonObject test)
    {
        var signed = Convert.ToInt32((string)test["unit"]!, 16) >= 0x80;
        int Number(string key) => (int)test[key]! is var raw && signed ? (short)raw : raw;
        var (value, low, high) = (Number("value"), Number("minimum"), Number("maximum"));
        var monitor = (string)test["monitor"]!;
        // All zeros stand for a test that has not run.
        return value == 0 && low == 0 && high == 0 || value >= low && value <= high ? null
            : new(at, IdOf(test), Say.With($"Test failed: {Tested(monitor)}"), Advice.After(Say.With($"The car's own test ({Tested(monitor)}) gave {value}, allowed is {low} to {high}."), Advice.ForTest(monitor)), false);
    }

    /// <summary>Names of the monitors as OBD (SAE J1979) numbers them.</summary>
    static string Tested(string monitor) => monitor switch
    {
        "01" => Say.It("front sensor"), "02" => Say.It("rear sensor"), "21" => Say.It("catalyst"), "41" => Say.It("front sensor heater"), "42" => Say.It("rear sensor heater"),
        "39" or "3A" or "3B" or "3C" or "3D" => Say.It("tank ventilation"), "81" => Say.It("fuel system"),
        "A1" => Say.It("misfires"), "A2" or "A3" or "A4" or "A5" => Say.With($"misfires of cylinder {monitor[1] - '1'}"), _ => Say.With($"number {monitor}"),
    };

    void Standing(Alert alert)
    {
        var news = lasting.Add(alert.Id);
        // The very first reading of a car only learns what is there.
        if (known is null || !news || known.Contains(alert.Id)) return;
        Raise(alert);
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

    void Raise(TimeSpan at, string id, string title, string text, bool urgent) => Raise(new(at, id, title, text, urgent));

    void Raise(Alert alert)
    {
        if (!raised.Add(alert.Id)) return;
        lock (alerts) alerts.Add(alert);
        Raised?.Invoke(alert);
    }

    public JsonArray ToJson() => new([.. All.Select(a => (JsonNode)new JsonObject
    {
        ["at_s"] = Math.Round(a.At.TotalSeconds, 1), ["what"] = a.Id, ["title"] = a.Title, ["text"] = a.Text, ["urgent"] = a.Urgent,
    })]);

    /// <summary>What a recording was warned about. Said in another language then, it is put together again from the values.</summary>
    /// <param name="again">Warnings the values of the recording give now.</param>
    public static List<Alert> Told(JsonNode? info, IReadOnlyList<Alert> again)
    {
        var told = FromJson(info?["warnings"]);
        return DriveSummary.SaidIn(info) == Say.Language ? told : [.. told.Select(a => (again.FirstOrDefault(b => b.Id == a.Id) ?? Again(a)) is { } same ? same with { At = a.At } : a)];

        Alert? Again(Alert a)
        {
            if (a.Id.StartsWith("code:")) return OfCode(a.At, a.Id["code:".Length..]);
            if (a.Id == IdleVacuum.Trouble) return Regex.Matches(a.Text, @"(\d+) kPa") is [var now, var normal] ? OfVacuum(a.At, (double.Parse(normal.Groups[1].Value), double.Parse(now.Groups[1].Value))) : null;
            return DriveSummary.States(info).SelectMany(s => s["mode_06"] as JsonArray ?? []).OfType<JsonObject>().Where(t => IdOf(t) == a.Id).Select(t => OfTest(a.At, t)).FirstOrDefault(t => t is not null);
        }
    }

    static List<Alert> FromJson(JsonNode? saved) => saved is not JsonArray all ? [] :
        [.. all.OfType<JsonObject>().Select(a => new Alert(TimeSpan.FromSeconds((double)a["at_s"]!), (string)a["what"]!, (string)a["title"]!, (string)a["text"]!, (bool)a["urgent"]!))];
}
