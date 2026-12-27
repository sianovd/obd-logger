using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>What the engine was doing when it misfired.</summary>
public enum Situation { ThrottleReleased, UnderLoad, Idle, Steady }

public sealed record Misfire(TimeSpan At, int Cylinder, int Count, Situation Situation);

/// <summary>The short answer after a drive: how often the engine misfired, where and when.</summary>
public sealed class DriveSummary
{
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
        if (name == "intake_pressure") Alerts.Vacuum(at, Vacuum, VacuumBefore);
        switch (name)
        {
            case "engine_speed":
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
            case "speed": speed = value; topSpeed = Math.Max(topSpeed, value); break;
            case "coolant": firstCoolant ??= value; topCoolant = Math.Max(topCoolant ?? value, value); Warmth.Coolant(value); break;
            case "on_lpg": (gas, fuelKnown) = (value == 1, true); break;
            case "intake_pressure":
                pressure.Enqueue((at, value));
                while (at - pressure.Peek().At > Window) pressure.Dequeue();
                break;
            case "misfires_cylinder_1" or "misfires_cylinder_2" or "misfires_cylinder_3" or "misfires_cylinder_4":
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
        Situation.ThrottleReleased => Say.It("on a closing throttle or a gear change"),
        Situation.UnderLoad => Say.It("on pressing the throttle"),
        Situation.Idle => Say.It("at idle"),
        _ => Say.It("in steady driving"),
    };

    public bool NearMisfire(TimeSpan mark) => misfires.Any(m => (m.At - mark).Duration() <= NearMark);

    /// <summary>The language a recording was summed up in; up to version 2.0 it was always Czech.</summary>
    internal static string SaidIn(JsonNode? info) => (string?)info?["language"] ?? "cs";

    /// <summary>What was read from the control unit during a drive, the newest first.</summary>
    internal static IEnumerable<JsonNode> States(JsonNode? info) =>
        new[] { info?["state_at_end"] }.Concat((info?["states_during_drive"] as JsonArray ?? []).Reverse()).Append(info?["state_at_start"]).OfType<JsonNode>();

    /// <summary>The sentences saved with a recording, or null when it has none. Those said in another language are made again from what was saved.</summary>
    public List<string>? Saved(JsonNode? info)
    {
        if (info?["summary"]?["sentences"] is not JsonArray told) return null;
        if (SaidIn(info) == Say.Language) return [.. told.Select(l => (string?)l ?? "")];
        static string[]? Codes(JsonNode? state) => state?["codes_stored"]?["codes"] is JsonArray codes ? [.. codes.Select(c => (string)c!)] : null;
        if (Codes(info["state_at_start"]) is { } before) this.Codes(before, States(info).Select(Codes).First(c => c is not null)!);
        if (info["kilometres"] is JsonArray route && route.Select(p => (double?)p?["total_km"]).OfType<double>().ToList() is { Count: > 0 } km) Mileage(km[0], km[^1]);
        if (info["battery"] is { } b) Battery((double?)(b["starts"] as JsonArray)?.LastOrDefault()?["lowest_at_start_V"], (double?)b["charging_V"], (double?)b["resting_ignition_off_V"]);
        return Lines(DriveAlerts.Told(info, Alerts.All));
    }

    /// <summary>Plain sentences for the owner.</summary>
    public List<string> Lines() => Lines(Alerts.All);

    /// <remarks>A number and its unit stay on one line.</remarks>
    List<string> Lines(IReadOnlyList<Alert> alerts) => [.. Sentences(alerts).Select(l =>
        System.Text.RegularExpressions.Regex.Replace(l, @"(\d) (°C|V|min|km/h|km)\b", "$1\u00A0$2").Replace("km/h", "km/\u2060h"))];

    List<string> Sentences(IReadOnlyList<Alert> alerts)
    {
        var lines = new List<string>();
        if (first is null) return [Say.It("The engine did not run during the recording.")];
        lines.Add(Say.With($"The engine ran for {Math.Max(1, Math.Round(running.TotalMinutes)):0} min, top speed {topSpeed:0} km/h."));
        if (mileage is { } km) lines.Add(km.From == km.To ? Say.With($"Mileage: {km.From.ToString("N0", Say.Culture)} km.")
            : Say.With($"Mileage: {km.From.ToString("N0", Say.Culture)} km at the beginning, {km.To.ToString("N0", Say.Culture)} km at the end."));
        foreach (var a in alerts) lines.Add(Say.With($"⚠ {a.Title} ({(int)a.At.TotalMinutes}:{a.At.Seconds:00} from the beginning). {a.Text}"));
        if (counterReadings == 0) lines.Add(Say.It("Misfires were not read."));
        else if (Total == 0) lines.Add(Say.It("The engine did not misfire once."));
        else
        {
            lines.Add(Say.With($"The engine misfired {Total}×: ") + string.Join(", ", misfires.GroupBy(m => m.Cylinder).OrderBy(g => g.Key).Select(g => Say.With($"cylinder {g.Key}: {g.Sum(m => m.Count)}×"))) + ".");
            lines.Add(Say.It("When it was: ") + string.Join(", ", misfires.GroupBy(m => m.Situation).OrderByDescending(g => g.Sum(m => m.Count)).Select(g => $"{Name(g.Key)} {g.Sum(m => m.Count)}×")) + ".");
        }
        if (marks.Count > 0) lines.Add(Say.With($"Notes: {marks.Count}. ") + (marks.Count(NearMisfire) is > 0 and var near
            ? Say.With($"At the same moment the engine misfired: {near}×.") : Say.It("The engine did not misfire at that moment.")));
        if (topCoolant is { } top) lines.Add(Say.With($"Engine temperature: {firstCoolant:0} °C at the beginning, {top:0} °C at most."));
        if (Warmth.Told(topCoolant) is { } warmth) lines.Add(warmth);
        if (Vacuum.Told() is { } vacuum) lines.Add(vacuum);
        if (fuelKnown && running > TimeSpan.Zero) lines.Add(onGas == TimeSpan.Zero ? Say.It("On petrol all the time.") : Say.With($"On LPG {onGas / running * 100:0} % of the time."));
        var battery = new List<string>();
        if (resting is { } r) battery.Add(Say.With($"{r.ToString("0.0", Say.Culture)} V at rest"));
        if (lowestAtStart is { } l) battery.Add(Say.With($"at least {l.ToString("0.0", Say.Culture)} V at starting"));
        if (charging is { } c) battery.Add(Say.With($"{c.ToString("0.0", Say.Culture)} V while driving"));
        if (battery.Count > 0) lines.Add(Say.It("Battery: ") + string.Join(", ", battery) + ".");
        if (codesCompared)
        {
            var added = codesAfter.Except(codesBefore).ToList();
            lines.Add(added.Count > 0 ? Say.With($"New faults: {string.Join(", ", added)}.") : codesAfter.Length > 0 ? Say.With($"No new fault. Stored: {string.Join(", ", codesAfter)}.") : Say.It("No stored fault."));
        }
        return lines;
    }

    public JsonObject ToJson() => new()
    {
        ["sentences"] = new JsonArray([.. Lines().Select(l => (JsonNode)l)]),
        ["misfires"] = new JsonArray([.. misfires.Select(m => (JsonNode)new JsonObject
        {
            ["at_s"] = Math.Round(m.At.TotalSeconds, 1), ["cylinder"] = m.Cylinder, ["count"] = m.Count, ["when"] = m.Situation.ToString(),
        })]),
        ["marks_s"] = new JsonArray([.. marks.Select(m => (JsonNode)Math.Round(m.TotalSeconds, 1))]),
    };
}
