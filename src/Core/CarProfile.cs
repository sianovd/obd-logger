using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ObdLogger;

/// <summary>One file in the folder profiles: what cars of one make, type, engine or equipment have in common.</summary>
/// <param name="Kind">common, make, type, engine, equipment or car. A later kind has the last word.</param>
/// <param name="Parts">Only in a car: the other layers it is made of.</param>
/// <param name="Protocols">Numbers the adapter knows them by: 6 is CAN, 3 to 5 the older K-Line, 0 lets the adapter search.</param>
/// <param name="Foreign">A car nobody set up: it is recorded, but keeps no service book.</param>
sealed record Layer(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("parts")] string[]? Parts = null,
    [property: JsonPropertyName("foreign")] bool Foreign = false,
    [property: JsonPropertyName("protocols")] string[]? Protocols = null,
    [property: JsonPropertyName("ident_request")] string? IdentRequest = null,
    [property: JsonPropertyName("values")] string? Values = null,
    [property: JsonPropertyName("remarks")] Dictionary<string, string>? Remarks = null,
    [property: JsonPropertyName("fuel")] string[]? Fuels = null,
    [property: JsonPropertyName("battery")] string? Battery = null,
    [property: JsonPropertyName("first_registration")] DateOnly? Registered = null,
    [property: JsonPropertyName("sources")] string[]? Sources = null,
    [property: JsonPropertyName("upkeep")] LayerCare[]? Upkeep = null,
    [property: JsonPropertyName("entries")] LayerEntry[]? Entries = null,
    [property: JsonPropertyName("mileage")] Dictionary<string, double>? Mileage = null);

/// <summary>A thing to look after. A field that is missing keeps what an earlier layer said.</summary>
/// <param name="More">Added to the note of the earlier layers instead of replacing it.</param>
/// <param name="Drop">This car does not have it.</param>
sealed record LayerCare(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("area")] string? Area = null,
    [property: JsonPropertyName("every_km")] int? Km = null,
    [property: JsonPropertyName("every_months")] int? Months = null,
    [property: JsonPropertyName("note")] string? Note = null,
    [property: JsonPropertyName("more")] string? More = null,
    [property: JsonPropertyName("due_without_entry")] bool? MissingIsDue = null,
    [property: JsonPropertyName("skip")] bool Drop = false);

sealed record LayerEntry(
    [property: JsonPropertyName("what")] string Care,
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("km")] double? Km,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("checked_only")] bool Checked = false);

/// <summary>Everything known about one car, put together from its layers.</summary>
public sealed class CarProfile
{
    /// <summary>Everything else in a recording hangs on it.</summary>
    public const string EngineSpeed = "010C";
    static readonly string[] Order = ["common", "make", "type", "engine", "equipment", "car"];

    readonly Dictionary<string, CarValue> byId;

    public string Id { get; }
    public string Name { get; }
    /// <summary>The name in the language of the owner.</summary>
    public string Title => Say.It(Name);
    public bool Foreign { get; }
    /// <summary>Names of the layers, from what all cars share to the car itself.</summary>
    public IReadOnlyList<string> Layers { get; }
    public IReadOnlyList<string> Protocols { get; }
    public string? IdentRequest { get; }
    public IReadOnlyDictionary<string, string> Remarks { get; }
    /// <summary>Empty when nobody said.</summary>
    public IReadOnlyList<string> Fuels { get; }
    public bool AgmBattery { get; }
    public DateOnly? Registered { get; }
    public IReadOnlyList<Care> Cares { get; }
    public IReadOnlyList<Entry> Entries { get; }
    public IReadOnlyDictionary<DateOnly, double> Mileage { get; }
    public IReadOnlyList<CarValue> Values { get; }
    /// <summary>Recorded by the main loop whenever the car has them: the common ones and the maker's own.</summary>
    public IReadOnlyList<Signal> Standard { get; }
    public IReadOnlyList<Signal> Makers { get; }

    internal CarProfile(string id, IReadOnlyDictionary<string, Layer> files)
    {
        var car = files[id];
        Id = id;
        Name = car.Name;
        Foreign = car.Foreign;
        // The sort is stable, so equipment keeps the order in which the car lists it.
        var layers = new[] { Profiles.Common }.Concat(car.Parts ?? []).Append(id)
            .Select(n => files.TryGetValue(n, out var l) ? l : throw new InvalidDataException($"Profile {id}: the file {n}.json is missing."))
            .OrderBy(l => Array.IndexOf(Order, l.Kind)).ToList();
        Layers = [.. layers.Select(l => l.Name)];
        T? Last<T>(Func<Layer, T?> of) where T : class => layers.Select(of).LastOrDefault(v => v is not null);
        Protocols = Last(l => l.Protocols) ?? ["0"];
        IdentRequest = Last(l => l.IdentRequest);
        Fuels = Last(l => l.Fuels) ?? [];
        AgmBattery = Last(l => l.Battery) == "AGM";
        Registered = car.Registered;
        Remarks = layers.SelectMany(l => l.Remarks ?? []).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Last().Value);

        Cares = Together(layers.SelectMany(l => l.Upkeep ?? []));
        Entries = [.. layers.SelectMany(l => l.Entries ?? []).Select(e => new Entry(e.Care, e.Date, e.Km, e.Text, e.Checked))];
        Mileage = layers.SelectMany(l => l.Mileage ?? []).ToDictionary(m => Maintenance.DayOf(m.Key), m => m.Value);

        var values = new List<CarValue>();
        foreach (var row in layers.Where(l => l.Values is not null).SelectMany(l => Profiles.Table(l.Values!)))
        {
            var at = values.FindIndex(v => v.Id == row.Id);
            if (at < 0) values.Add(row);
            // What an earlier layer keeps private stays so.
            else values[at] = row with { Private = row.Private || values[at].Private };
        }
        var shared = values.GroupBy(v => v.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        Values = [.. values.Select(v => v with { NameIsShared = shared.Contains(v.Name) })];
        byId = Values.ToDictionary(v => v.Id);
        var main = Values.Where(v => v.IsMain).OrderBy(v => v.Turn).ToList();
        Standard = [.. main.Where(v => !v.IsMakers).Select(v => v.ToSignal())];
        Makers = [.. main.Where(v => v.IsMakers).Select(v => v.ToSignal())];
    }

    public CarValue? Find(string id) => byId.GetValueOrDefault(id);

    static List<Care> Together(IEnumerable<LayerCare> all)
    {
        var cares = new List<Care>();
        foreach (var c in all)
        {
            var at = cares.FindIndex(k => k.Id == c.Id);
            if (c.Drop) { if (at >= 0) cares.RemoveAt(at); continue; }
            var known = at >= 0 ? cares[at] : new Care(c.Id, c.Name ?? throw new InvalidDataException($"The upkeep {c.Id} has no name."), null, null, "");
            var merged = known with
            {
                Name = c.Name ?? known.Name, Area = c.Area ?? known.Area, Km = c.Km ?? known.Km, Months = c.Months ?? known.Months,
                MissingIsDue = c.MissingIsDue ?? known.MissingIsDue, Note = $"{c.Note ?? known.Note}\n{c.More}".Trim(),
            };
            if (at >= 0) cares[at] = merged; else cares.Add(merged);
        }
        // Parts of one place stay together, whichever layer they came from.
        var areas = cares.Select(c => c.Area).Distinct().ToList();
        return [.. cares.OrderBy(c => areas.IndexOf(c.Area))];
    }
}

/// <summary>The cars the application knows. A new one is a new file in the folder profiles, no code.</summary>
public static class Profiles
{
    internal const string Common = "all-cars";
    const string Folder = "profiles/";
    static readonly JsonSerializerOptions Strict = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, ReadCommentHandling = JsonCommentHandling.Skip };
    static readonly string[] Files = [.. typeof(Profiles).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(Folder)).Select(n => n[Folder.Length..]).Order(StringComparer.Ordinal)];
    static readonly Dictionary<string, List<CarValue>> Tables = Files.Where(f => f.EndsWith(".tsv")).ToDictionary(f => f, Read);

    /// <summary>The owner's cars first, the unknown one last.</summary>
    public static readonly IReadOnlyList<CarProfile> Cars = Build();
    /// <summary>For a car that is none of the known ones.</summary>
    public static CarProfile Unknown => Cars.First(c => c.Foreign);
    public static CarProfile? Find(string? id) => Cars.FirstOrDefault(c => c.Id == id);

    internal static List<CarValue> Table(string file) => Tables.TryGetValue(file, out var t) ? t : throw new InvalidDataException($"The file {file} is missing.");
    /// <summary>What any of the cars may be asked for.</summary>
    internal static IEnumerable<CarValue> AllValues => Tables.Values.SelectMany(t => t);

    static StreamReader Open(string file) => new(typeof(Profiles).Assembly.GetManifestResourceStream(Folder + file)!);

    static List<CarProfile> Build()
    {
        var layers = new Dictionary<string, Layer>();
        foreach (var file in Files.Where(f => f.EndsWith(".json")))
        {
            using var reader = Open(file);
            try { layers[file[..^5]] = JsonSerializer.Deserialize<Layer>(reader.ReadToEnd(), Strict)!; }
            catch (JsonException e) { throw new InvalidDataException($"Profile {file}: {e.Message}", e); }
        }
        return [.. layers.Where(l => l.Value.Kind == "car").Select(l => new CarProfile(l.Key, layers)).OrderBy(c => c.Foreign)];
    }

    static List<CarValue> Read(string file)
    {
        using var reader = Open(file);
        reader.ReadLine();
        var values = new List<CarValue>();
        while (reader.ReadLine() is { } line)
        {
            var c = line.Split('\t');
            var states = c[10].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=')).ToDictionary(s => int.Parse(s[0]), s => s[1]);
            double Number(string s) => double.Parse(s, CultureInfo.InvariantCulture);
            var reading = c[13].Split(' ');
            values.Add(new(c[0], c[1], c[2], c[3], int.Parse(c[4]), int.Parse(c[5]), c[6] == "1", Number(c[7]), Number(c[8]), c[9] == "read", c[9] == "never", states)
            {
                Key = c[11], ReplyLength = c[12] == "" ? null : int.Parse(c[12]), Turn = reading.Length > 1 ? int.Parse(reading[1]) : 0,
                Speed = reading[0] switch { "fast" => Speed.Fast, "medium" => Speed.Medium, "slow" => Speed.Slow, "" => Speed.Extra, var other => throw new InvalidDataException($"{file}: {c[0]} has an unknown speed {other}.") },
            });
        }
        return values;
    }
}
