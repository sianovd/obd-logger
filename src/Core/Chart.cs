namespace ObdLogger;

public sealed record Line(string Name, string Label);

/// <summary>What is drawn together. The first line of a chart is blue, the second orange.</summary>
/// <param name="Least">The smallest height of the scale, so noise of a steady value does not look like a storm.</param>
public sealed record Chart(string Title, string Unit, string Format, double Least, params Line[] Lines)
{
    public static readonly Chart[] All =
    [
        new("Otáčky", "ot./min", "0", 500, new Line("otacky", "Otáčky")),
        new("Rychlost", "km/h", "0", 20, new Line("rychlost", "Rychlost")),
        new("Tlak v sání (zatížení motoru)", "kPa", "0", 20, new Line("tlak_sani", "Tlak v sání")),
        new("Průtok vzduchu (zatížení motoru)", "g/s", "0.0", 5, new Line("prutok_vzduchu", "Průtok vzduchu")),
        new("Kyslíkové sondy", "V", "0.00", 0.5, new("sonda_predni", "Přední"), new("sonda_zadni", "Zadní")),
        new("Oprava směsi", "%", "0.0", 10, new("korekce_kratka", "Okamžitá"), new("korekce_dlouha", "Naučená")),
        new("Předstih zapalování", "°", "0.0", 10, new Line("predstih", "Předstih")),
        new("Teplota", "°C", "0", 10, new("chladivo", "Motor"), new("nasavany_vzduch", "Nasávaný vzduch")),
        new("Napětí baterie", "V", "0.0", 1, new Line("napeti_adapteru", "Napětí")),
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
