namespace ObdLogger;

public sealed record Line(string Name, string Label);

/// <summary>What is drawn together. The first line of a chart is blue, the second orange.</summary>
/// <param name="Least">The smallest height of the scale, so noise of a steady value does not look like a storm.</param>
public sealed record Chart(string Title, string Unit, string Format, double Least, params Line[] Lines)
{
    public static Chart[] All =>
    [
        new(Say.It("Revs"), Say.It("rpm"), "0", 500, new Line("engine_speed", Say.It("Revs"))),
        new(Say.It("Speed"), "km/h", "0", 20, new Line("speed", Say.It("Speed"))),
        new(Say.It("Intake pressure (engine load)"), "kPa", "0", 20, new Line("intake_pressure", Say.It("Intake pressure"))),
        new(Say.It("Air flow (engine load)"), "g/s", "0.0", 5, new Line("air_flow", Say.It("Air flow"))),
        new(Say.It("Oxygen sensors"), "V", "0.00", 0.5, new("front_sensor", Say.It("Front")), new("rear_sensor", Say.It("Rear"))),
        new(Say.It("Mixture correction"), "%", "0.0", 10, new("short_trim", Say.It("Short-term")), new("long_trim", Say.It("Long-term"))),
        new(Say.It("Ignition advance"), "°", "0.0", 10, new Line("ignition_advance", Say.It("Advance"))),
        new(Say.It("Temperature"), "°C", "0", 10, new("coolant", Say.It("Engine")), new("intake_air", Say.It("Intake air"))),
        new(Say.It("Battery voltage"), "V", "0.0", 1, new Line("adapter_voltage", Say.It("Voltage"))),
    ];

    /// <summary>Round numbers around the values.</summary>
    public static (double Low, double High, double Step) Scale(double low, double high, double least)
    {
        if (high - low < least) { var middle = (low + high) / 2; (low, high) = (Math.Min(low, middle - least / 2), Math.Max(high, middle + least / 2)); }
        var raw = (high - low) / 3;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 5, 10 }.Select(n => n * power).First(n => n >= raw * 0.999);
        return (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step, step);
    }
}
