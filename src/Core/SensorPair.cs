namespace ObdLogger;

/// <summary>
/// Compares the oxygen sensors before and behind the catalyst. A catalyst that stores oxygen keeps the one behind it calm
/// while the one before it swings. Only steady driving with a warm engine counts; a closed throttle stops the fuel and moves both.
/// </summary>
public sealed class SensorPair
{
    static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    readonly List<double> front = [], rear = [], pressure = [];
    readonly List<double> shares = [];
    TimeSpan began;
    double speed, coolant;

    /// <summary>Swing of the rear sensor in per cent of the front one, the middle one of all steady stretches; null with too few of them.</summary>
    public int? Share => shares.Count < 6 ? null : (int)Math.Round(100 * shares.Order().ElementAt(shares.Count / 2));

    public void Value(string name, TimeSpan at, double value)
    {
        switch (name)
        {
            case "speed": speed = value; break;
            case "coolant": coolant = value; break;
            case "intake_pressure": pressure.Add(value); break;
            case "front_sensor": front.Add(value); break;
            case "rear_sensor": rear.Add(value); break;
            default: return;
        }
        if (at - began < Window) return;
        if (speed >= 40 && coolant >= 75 && front.Count >= 15 && rear.Count >= 15 && pressure.Count >= 5
            && pressure.Max() - pressure.Min() <= 15 && Swing(front) is >= 0.3 and var before)
            shares.Add(Swing(rear) / before);
        front.Clear();
        rear.Clear();
        pressure.Clear();
        began = at;
    }

    /// <summary>Without the outermost readings, one of which may be a glitch.</summary>
    static double Swing(List<double> values)
    {
        var sorted = values.Order().ToList();
        var cut = sorted.Count / 20;
        return sorted[^(cut + 1)] - sorted[cut];
    }
}
