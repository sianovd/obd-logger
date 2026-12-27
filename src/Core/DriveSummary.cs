using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>What the engine was doing when it misfired.</summary>
public enum Situation { ThrottleReleased, UnderLoad, Idle, Steady }

public sealed record Misfire(TimeSpan At, int Cylinder, int Count, Situation Situation);

/// <summary>The short answer after a drive: how often the engine misfired, where and when.</summary>
public sealed class DriveSummary
{
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    static readonly TimeSpan Window = TimeSpan.FromSeconds(4), NearMark = TimeSpan.FromSeconds(5);

    readonly Queue<(TimeSpan At, double Kpa)> pressure = new();
    readonly double?[] counters = new double?[5];
    readonly List<Misfire> misfires = [];
    readonly List<TimeSpan> marks = [];
    double rpm, speed, topSpeed;
    double? firstCoolant, topCoolant, lowestAtStart, charging, resting;
    TimeSpan? ran, first;
    TimeSpan running, onGas;
    bool gas, fuelKnown;
    int counterReadings;
    string[] codesBefore = [], codesAfter = [];
    bool codesCompared;
    (double From, double To)? mileage;

    /// <summary>What was strange about the drive.</summary>
    public DriveAlerts Alerts { get; } = new();
    public SensorPair Sensors { get; } = new();
    public Warmth Warmth { get; } = new();
    public IdleVacuum Vacuum { get; } = new();
    /// <summary>Numbers of the earlier drives; without them the vacuum is only measured, not judged.</summary>
    public VacuumHistory VacuumBefore { get; set; } = VacuumHistory.None;
    public IReadOnlyList<Misfire> Misfires => misfires;
    public IReadOnlyList<TimeSpan> Marks => marks;
    public TimeSpan Running => running;
    public double? TopCoolant => topCoolant;
    public double? Charging => charging;
    /// <summary>Misfires that a closing throttle does not explain.</summary>
    public int Unexplained => misfires.Where(m => m.Situation != Situation.ThrottleReleased).Sum(m => m.Count);
    public (double From, double To)? Kilometres => mileage;
    public double? LowestAtStart => lowestAtStart;
    public int Total => misfires.Sum(m => m.Count);

    public void Mark(TimeSpan at) => marks.Add(at);

    public void Codes(IEnumerable<string> before, IEnumerable<string> after) => (codesBefore, codesAfter, codesCompared) = ([.. before], [.. after], true);

    public void Mileage(double from, double to) => mileage = (from, to);

    public void Battery(double? atStart, double? whileCharging, double? withIgnitionOff) => (lowestAtStart, charging, resting) = (atStart, whileCharging, withIgnitionOff);

    public void Value(string name, TimeSpan at, double value)
    {
        Alerts.Value(name, at, value);
        Sensors.Value(name, at, value);
        Vacuum.Value(name, at, value);
        if (name == "tlak_sani") Alerts.Vacuum(at, Vacuum, VacuumBefore);
        switch (name)
        {
            case "otacky":
                if (value > 0 && ran is { } last && at - last < TimeSpan.FromSeconds(3))
                {
                    running += at - last;
                    Warmth.Ran(at - last);
                    if (gas) onGas += at - last;
                }
                ran = value > 0 ? at : null;
                first ??= value > 0 ? at : null;
                rpm = value;
                break;
            case "rychlost": speed = value; topSpeed = Math.Max(topSpeed, value); break;
            case "chladivo": firstCoolant ??= value; topCoolant = Math.Max(topCoolant ?? value, value); Warmth.Coolant(value); break;
            case "jede_na_lpg": (gas, fuelKnown) = (value == 1, true); break;
            case "tlak_sani":
                pressure.Enqueue((at, value));
                while (at - pressure.Peek().At > Window) pressure.Dequeue();
                break;
            case "vynechani_valec_1" or "vynechani_valec_2" or "vynechani_valec_3" or "vynechani_valec_4":
                var cylinder = name[^1] - '0';
                counterReadings++;
                // The unit counts since some earlier moment and may start again from zero.
                if (counters[cylinder] is { } before && value > before)
                {
                    misfires.Add(new(at, cylinder, (int)(value - before), Now(at)));
                    Alerts.Misfired(misfires[^1]);
                }
                counters[cylinder] = value;
                break;
        }
    }

    Situation Now(TimeSpan at)
    {
        var recent = pressure.Where(p => at - p.At <= Window).Select(p => p.Kpa).ToList();
        if (recent.Count > 0)
        {
            // The pressure in the intake falls when the throttle closes, while changing gear too.
            var (top, fall) = (recent[0], 0.0);
            foreach (var kpa in recent) (top, fall) = (Math.Max(top, kpa), Math.Max(fall, top - kpa));
            if (fall >= 15) return Situation.ThrottleReleased;
        }
        if (speed == 0 && rpm < 1200) return Situation.Idle;
        return recent.Count > 0 && recent.Average() >= 60 ? Situation.UnderLoad : Situation.Steady;
    }

    static string Name(Situation s) => s switch
    {
        Situation.ThrottleReleased => "při ubrání plynu nebo řazení",
        Situation.UnderLoad => "při šlápnutí na plyn",
        Situation.Idle => "na volnoběh",
        _ => "při klidné jízdě",
    };

    public bool NearMisfire(TimeSpan mark) => misfires.Any(m => (m.At - mark).Duration() <= NearMark);

    /// <summary>Plain sentences for the owner.</summary>
    /// <remarks>A number and its unit stay on one line.</remarks>
    public List<string> Lines() => [.. Sentences().Select(l =>
        System.Text.RegularExpressions.Regex.Replace(l, @"(\d) (°C|V|min|km/h|km)\b", "$1\u00A0$2").Replace("km/h", "km/\u2060h"))];

    List<string> Sentences()
    {
        var lines = new List<string>();
        if (first is null) return ["Motor během záznamu neběžel."];
        lines.Add($"Motor běžel {Math.Max(1, Math.Round(running.TotalMinutes)):0} min, nejvyšší rychlost {topSpeed:0} km/h.");
        if (mileage is { } km) lines.Add(km.From == km.To ? $"Stav kilometrů: {km.From.ToString("N0", Czech)} km."
            : $"Stav kilometrů: na začátku {km.From.ToString("N0", Czech)} km, na konci {km.To.ToString("N0", Czech)} km.");
        foreach (var a in Alerts.All) lines.Add($"⚠ {a.Title} ({(int)a.At.TotalMinutes}:{a.At.Seconds:00} od začátku). {a.Text}");
        if (counterReadings == 0) lines.Add("Vynechávání jsem nepřečetl.");
        else if (Total == 0) lines.Add("Motor nevynechal ani jednou.");
        else
        {
            lines.Add($"Motor vynechal {Total}×: " + string.Join(", ", misfires.GroupBy(m => m.Cylinder).OrderBy(g => g.Key).Select(g => $"válec {g.Key}: {g.Sum(m => m.Count)}×")) + ".");
            lines.Add("Kdy to bylo: " + string.Join(", ", misfires.GroupBy(m => m.Situation).OrderByDescending(g => g.Sum(m => m.Count)).Select(g => $"{Name(g.Key)} {g.Sum(m => m.Count)}×")) + ".");
        }
        if (marks.Count > 0) lines.Add($"Poznámky: {marks.Count}. " + (marks.Count(NearMisfire) is > 0 and var near
            ? $"Ve stejné chvíli motor vynechal: {near}×." : "Motor v tu chvíli nevynechal."));
        if (topCoolant is { } top) lines.Add($"Teplota motoru: na začátku {firstCoolant:0} °C, nejvíc {top:0} °C.");
        if (Warmth.Told(topCoolant) is { } warmth) lines.Add(warmth);
        if (Vacuum.Told() is { } vacuum) lines.Add(vacuum);
        if (fuelKnown && running > TimeSpan.Zero) lines.Add(onGas == TimeSpan.Zero ? "Celou dobu na benzín." : $"Na LPG {onGas / running * 100:0} % času.");
        var battery = new List<string>();
        if (resting is { } r) battery.Add($"v klidu {r.ToString("0.0", Czech)} V");
        if (lowestAtStart is { } l) battery.Add($"při startu nejméně {l.ToString("0.0", Czech)} V");
        if (charging is { } c) battery.Add($"za jízdy {c.ToString("0.0", Czech)} V");
        if (battery.Count > 0) lines.Add("Baterie: " + string.Join(", ", battery) + ".");
        if (codesCompared)
        {
            var added = codesAfter.Except(codesBefore).ToList();
            lines.Add(added.Count > 0 ? $"Nové chyby: {string.Join(", ", added)}." : codesAfter.Length > 0 ? $"Žádná nová chyba. Uložené: {string.Join(", ", codesAfter)}." : "Žádná uložená chyba.");
        }
        return lines;
    }

    public JsonObject ToJson() => new()
    {
        ["vety"] = new JsonArray([.. Lines().Select(l => (JsonNode)l)]),
        ["vynechani"] = new JsonArray([.. misfires.Select(m => (JsonNode)new JsonObject
        {
            ["cas_s"] = Math.Round(m.At.TotalSeconds, 1), ["valec"] = m.Cylinder, ["pocet"] = m.Count, ["kdy"] = Name(m.Situation),
        })]),
        ["znacky_s"] = new JsonArray([.. marks.Select(m => (JsonNode)Math.Round(m.TotalSeconds, 1))]),
    };
}
