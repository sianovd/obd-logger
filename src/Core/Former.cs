using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>Files, keys and signals once had Czech names. What was saved then is read through this table, former-names.tsv; only the new names are written.</summary>
public static class Former
{
    static readonly Dictionary<string, string> Exact = [];
    static readonly List<(string From, string To)> Starts = [];
    /// <summary>What a person or the application wrote as text stays as it was.</summary>
    static readonly HashSet<string> Texts = ["text", "name", "note", "title", "sentences"];

    static Former()
    {
        foreach (var (from, to) in Table.Read("former-names.tsv"))
            if (from.EndsWith('*')) Starts.Add((from[..^1], to[..^1])); else Exact.Add(from, to);
        Starts.Sort((a, b) => b.From.Length - a.From.Length);
    }

    /// <summary>The present name; one that has none is returned as it is.</summary>
    public static string Of(string name) =>
        Exact.TryGetValue(name, out var now) ? now
        // An id with something added: a kind of fault or how urgent a care is.
        : name.IndexOf(':') is > 0 and var colon && Exact.TryGetValue(name[..colon], out var head) ? head + name[colon..]
        : Starts.FirstOrDefault(s => name.StartsWith(s.From, StringComparison.Ordinal)) is { From: { } from, To: var to } ? to + Of(name[from.Length..])
        : name;

    /// <summary>Everything a present name was called before.</summary>
    public static IEnumerable<string> Names(string now) => Exact.Where(e => e.Value == now).Select(e => e.Key);

    /// <summary>The start of a file name, the present or a former one, for a regular expression.</summary>
    public static string AnyOf(string now) => $"(?:{string.Join('|', Names(now).Prepend(now))})";

    /// <summary>A saved file with the present keys and words.</summary>
    public static JsonNode? Json(JsonNode? saved) => saved switch
    {
        JsonObject o => Object(o),
        JsonArray a => new JsonArray([.. a.Select(Json)]),
        JsonValue v when v.TryGetValue(out string? word) => Of(word),
        _ => saved?.DeepClone(),
    };

    static JsonObject Object(JsonObject old)
    {
        var now = new JsonObject();
        foreach (var (key, value) in old) now[Of(key)] = Texts.Contains(Of(key)) && value is not JsonObject ? value?.DeepClone() : Json(value);
        return now;
    }

    /// <summary>A setting of the application: its key and the words in it.</summary>
    public static (string Key, string? Value) Setting(string key, string? value)
    {
        var now = Of(key);
        return (now, value is null ? null : now == "car" || now.StartsWith("drive_") || now.StartsWith("read") ? Of(value)
            : now.StartsWith("troubles_") ? string.Join(' ', value.Split(' ').Select(Of)) : value);
    }

    /// <summary>Path of a file or folder: under its present name, or under a former one where only that is there.</summary>
    public static string PathOf(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        return Path.Exists(path) ? path : Names(name).Select(n => Path.Combine(folder, n)).FirstOrDefault(Path.Exists) ?? path;
    }
}
