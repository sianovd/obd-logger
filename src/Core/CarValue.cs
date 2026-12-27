using System.Globalization;
using System.Text;

namespace ObdLogger;

/// <summary>One value a car should be able to give: a row of a table in the folder profiles.</summary>
/// <param name="Id">Request as sent: 01 and two digits for the common ones, 22 and four for the maker's own.</param>
/// <param name="Bit">Position from the highest bit of the first data byte.</param>
/// <param name="Bits">Zero when the content is known only as raw bytes.</param>
/// <param name="Private">Immobilizer and identification numbers, never read.</param>
public sealed record CarValue(string Id, string Group, string Name, string Unit, int Bit, int Bits, bool Signed,
    double Factor, double Offset, bool ReadByDefault, bool Private, IReadOnlyDictionary<int, string> States)
{
    /// <summary>Name in a recording; only values the main loop reads have one of their own.</summary>
    public string Key { get; init; } = "";
    /// <summary>Data bytes in the reply when there are more of them than the number takes.</summary>
    public int? ReplyLength { get; init; }
    public Speed Speed { get; init; } = Speed.Extra;
    /// <summary>Place among the main values.</summary>
    public int Turn { get; init; }
    public bool NameIsShared { get; init; }
    /// <summary>The name in the language of the owner.</summary>
    public string Title => Say.It(Name);

    public bool IsMain => Key != "";
    public bool IsMakers => Id.Length == 6;
    public bool Safe => !Private && CommandGuard.IsAllowed(Id);
    public bool HasNumber => Bits > 0;
    int Length => (Bit + Bits + 7) / 8;

    /// <summary>Number from the data bytes, or null when they are too few.</summary>
    public double? Decode(ReadOnlySpan<byte> data)
    {
        if (!HasNumber || data.Length < Length) return null;
        long number = 0;
        for (var i = Bit; i < Bit + Bits; i++) number = number << 1 | (uint)(data[i / 8] >> 7 - i % 8 & 1);
        if (Signed && number >> Bits - 1 == 1) number -= 1L << Bits;
        return number * Factor + Offset;
    }

    public string Show(double value) => States.TryGetValue((int)value, out var state) ? Say.It(state)
        : $"{value.ToString(Math.Abs(Factor) >= 1 ? "0" : Math.Abs(value) >= 100 ? "0.#" : "0.##", Say.Culture)} {Say.It(Unit)}".TrimEnd();

    public string RecordedAs => IsMain ? Key : NameIsShared ? $"{Slug(Name)}_{Id.ToLowerInvariant()}" : Slug(Name);

    /// <summary>The value as an ordinary part of a recording.</summary>
    public Signal ToSignal() => new(IsMakers ? Id : Id[2..], RecordedAs, RecordedUnit, ReplyLength ?? Length, Speed, d => Decode(d) ?? double.NaN);

    /// <summary>The main values keep the plain units older recordings have.</summary>
    string RecordedUnit => !IsMain ? Unit : Key.StartsWith("misfires") ? "count" : Key.EndsWith("_lpg") ? "0/1" : Unit switch { "rpm" => "1/min", "°C" => "C", "°" => "deg", _ => Unit };

    static string Slug(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (char.IsAsciiLetterOrDigit(c)) text.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && text.Length > 0 && text[^1] != '_') text.Append('_');
        return text.ToString().Trim('_');
    }
}

/// <summary>What the owner wants recorded. Nothing has to be chosen: without a choice everything the car gives is.</summary>
public sealed record Choice(IReadOnlySet<string> Skipped, IReadOnlyList<CarValue> Extra)
{
    /// <summary>The rest of what the car can give. It changes seldom or says little, so it is read seldom.</summary>
    public IReadOnlyList<CarValue> Rare { get; init; } = [];

    public static readonly Choice Nothing = new(new HashSet<string>(), []);

    public static bool Wanted(CarValue value, IReadOnlyDictionary<string, bool> decisions) =>
        value.Id == CarProfile.EngineSpeed || value.Safe && value.HasNumber && decisions.GetValueOrDefault(value.Id, true);

    /// <summary>Bytes nobody can translate yet; they are kept so that they can be once somebody knows how.</summary>
    static bool OnlyRaw(CarValue v, IReadOnlyDictionary<string, bool> decisions) => v is { Safe: true, HasNumber: false, IsMakers: true } && decisions.GetValueOrDefault(v.Id, true);

    /// <param name="able">Whether the last check found the value; null when it was not tried.</param>
    public static Choice From(CarProfile car, IReadOnlyDictionary<string, bool> decisions, Func<string, bool?> able) => new(
        car.Values.Where(v => v.IsMain && !Wanted(v, decisions)).Select(v => v.Id).ToHashSet(),
        [.. Others(car, decisions, able).Where(v => Often(v, decisions))])
    {
        Rare = [.. Others(car, decisions, able).Where(v => !Often(v, decisions))],
    };

    static bool Often(CarValue v, IReadOnlyDictionary<string, bool> decisions) => v.ReadByDefault || decisions.ContainsKey(v.Id);
    static IEnumerable<CarValue> Others(CarProfile car, IReadOnlyDictionary<string, bool> decisions, Func<string, bool?> able) =>
        car.Values.Where(v => !v.IsMain && (Wanted(v, decisions) || OnlyRaw(v, decisions)) && able(v.Id) != false);
}
