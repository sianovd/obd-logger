using System.Text.Json.Nodes;
using Android.Content;

namespace ObdLogger.App;

/// <summary>What the last check found in each car and what the owner decided about each value.</summary>
static class ValueStore
{
    static readonly Dictionary<string, Dictionary<string, Checked>> results = [];

    public static string File(CarProfile car) => "car-values" + CarStore.Suffix(car);
    static string Prefix(CarProfile car) => $"read{CarStore.Suffix(car)}_";
    static string PathIn(Context c, CarProfile car) => Former.PathOf(c.FilesDir!.AbsolutePath, File(car) + ".json");

    public static IReadOnlyDictionary<string, Checked> Results(Context c, CarProfile car)
    {
        lock (results)
        {
            if (results.TryGetValue(car.Id, out var known)) return known;
            try { return results[car.Id] = System.IO.File.Exists(PathIn(c, car)) ? CarCheck.FromJson(System.IO.File.ReadAllText(PathIn(c, car))) : []; }
            catch (System.Text.Json.JsonException) { return results[car.Id] = []; }
        }
    }

    /// <summary>An interrupted check keeps what was known before about the values it did not reach.</summary>
    public static void Save(Context c, CarProfile car, IReadOnlyDictionary<string, Checked> found)
    {
        var all = new Dictionary<string, Checked>(Results(c, car));
        foreach (var (id, value) in found) all[id] = value;
        var json = CarCheck.ToJson(car, all, DateTime.Now).ToJsonString(new() { WriteIndented = true });
        System.IO.File.WriteAllText(Path.Combine(c.FilesDir!.AbsolutePath, File(car) + ".json"), json);
        lock (results) results[car.Id] = all;
        new Downloads(c).WriteInfo(File(car), json);
    }

    /// <summary>The visible copy to be sent; one made before is under its former name.</summary>
    public static string Copy(Context c, CarProfile car)
    {
        new Downloads(c).WriteInfo(File(car), Former.Json(JsonNode.Parse(System.IO.File.ReadAllText(PathIn(c, car))))!.ToJsonString(new() { WriteIndented = true }));
        return File(car);
    }

    public static Dictionary<string, bool> Decisions(Context c, CarProfile car) =>
        RecordingService.Settings(c).All!.Where(s => s.Key.StartsWith(Prefix(car))).ToDictionary(s => s.Key[Prefix(car).Length..], s => Convert.ToBoolean(s.Value.ToString()));

    public static void Decide(Context c, CarProfile car, string id, bool read) => RecordingService.Settings(c).Edit()!.PutBoolean(Prefix(car) + id, read)!.Apply();

    public static Choice Choice(Context c, CarProfile car)
    {
        var known = Results(c, car);
        return ObdLogger.Choice.From(car, Decisions(c, car), id => known.GetValueOrDefault(id)?.Ability is { } a ? a is Ability.Yes or Ability.RawOnly : null);
    }
}
