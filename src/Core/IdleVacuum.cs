using System.Globalization;

namespace ObdLogger;

/// <summary>
/// How much lower than outside the pressure in the intake is while the warm engine idles. An engine that seals well sucks more,
/// so a number that falls over many drives points to false air, valves out of adjustment or lost compression. It cannot tell
/// the cylinder and does not replace measuring the compression.
/// </summary>
public sealed class IdleVacuum
{
    public const string Trouble = "vacuum";
    static readonly TimeSpan Stretch = TimeSpan.FromSeconds(2), Gap = TimeSpan.FromSeconds(1.5);
    const int StretchesNeeded = 3;
    /// <summary>Drives that teach what is normal, and the last ones that all have to be worse.</summary>
    public const int Learning = 5, Confirming = 3;
    /// <summary>In kPa. Lights, the fan and the heated window move the number by a few.</summary>
    public const double Worse = 6;

    readonly List<(TimeSpan At, double Kpa)> calm = [];
    readonly List<double> petrol = [], gas = [];
    double? rpm, speed, outside, barometer;
    double coolant;
    bool onGas, cooling;

    public double? Petrol => Middle(petrol);
    public double? Gas => Middle(gas);

    double? Middle(List<double> pressures) => pressures.Count < StretchesNeeded || (barometer ?? outside) is not { } air ? null
        : Math.Round(air - pressures.Order().ElementAt(pressures.Count / 2), 1);

    public void Value(string name, TimeSpan at, double value)
    {
        switch (name)
        {
            case "engine_speed": rpm = value; break;
            case "speed": speed = value; break;
            case "coolant": coolant = value; break;
            case "on_lpg":
                if (onGas != (value == 1)) calm.Clear();
                onGas = value == 1;
                break;
            case "raised_idle_for_air_conditioning": cooling = value > 0; break;
            // The maker's value is in millibars.
            case "atmospheric_pressure_222009": barometer = value / 10; break;
            case "intake_pressure": Pressure(at, value); return;
            default: return;
        }
        if (!Idles) calm.Clear();
    }

    bool Idles => rpm is >= 600 and <= 1000 && speed == 0 && coolant >= Warmth.Warm && !cooling;

    void Pressure(TimeSpan at, double kpa)
    {
        // After the engine stops the intake fills with the outside air.
        if (rpm == 0) outside = Math.Max(outside ?? kpa, kpa);
        if (!Idles) return;
        if (calm.Count > 0 && at - calm[^1].At > Gap) calm.Clear();
        calm.Add((at, kpa));
        if (at - calm[0].At < Stretch) return;
        // A touch of the pedal or an engine still settling is not idling.
        if (calm.Count >= 5 && calm.Max(c => c.Kpa) - calm.Min(c => c.Kpa) <= 4)
            (onGas ? gas : petrol).Add(calm.Select(c => c.Kpa).Order().ElementAt(calm.Count / 2));
        calm.Clear();
    }

    /// <summary>What is normal for the car and what it has now, when it got clearly worse; null when it did not or too little is known.</summary>
    /// <param name="drives">One number for each drive on one fuel, the oldest first.</param>
    public static (double Normal, double Now)? Weakened(IReadOnlyList<double> drives)
    {
        if (drives.Count < Learning + Confirming) return null;
        var normal = drives.Take(Learning).Order().ElementAt(Learning / 2);
        var now = drives.TakeLast(Confirming).ToList();
        return now.All(n => normal - n >= Worse) ? (normal, now.Order().ElementAt(Confirming / 2)) : null;
    }

    public static string Advice((double Normal, double Now) w) =>
        Say.With($"At idle the vacuum is {w.Now:0} kPa, before it was {w.Normal:0} kPa. It may be false air, valve adjustment or weaker compression. Have it checked.");

    /// <summary>The sentence for the summary of a drive.</summary>
    public string? Told()
    {
        List<string> parts = [];
        if (Petrol is { } p) parts.Add(Say.With($"{p:0} kPa on petrol"));
        if (Gas is { } g) parts.Add(Say.With($"{g:0} kPa on LPG"));
        return parts.Count == 0 ? null : Say.With($"Intake vacuum at idle: {string.Join(", ", parts)}. The higher, the better the engine seals.");
    }

    // What a device remembers between drives

    public static List<double> Read(string? saved) =>
        [.. (saved ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => double.Parse(n, CultureInfo.InvariantCulture))];

    /// <summary>The first drives say what is normal, so they are kept for good.</summary>
    public static string Write(IReadOnlyList<double> before, double now)
    {
        List<double> all = [.. before, now];
        if (all.Count > 30) all.RemoveAt(Learning);
        return string.Join(' ', all.Select(n => n.ToString(CultureInfo.InvariantCulture)));
    }
}

/// <summary>Earlier numbers of one car, the oldest first.</summary>
public sealed record VacuumHistory(IReadOnlyList<double> Petrol, IReadOnlyList<double> Gas)
{
    public static readonly VacuumHistory None = new([], []);
}
