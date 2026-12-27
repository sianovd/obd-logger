using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>What a person typed and everything known at that moment. It is a file of its own, so a
/// note neither needs a running recording nor can damage one.</summary>
public static class OwnerNote
{
    const string Prefix = "poznamka-";

    /// <param name="recording">Name of the running recording, or null.</param>
    public static string FileName(string? recording, DateTime saved) =>
        (recording is null ? "" : recording + "-") + Prefix + saved.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);

    /// <param name="typingFrom">When the first letter was typed: closest to what the note is about.</param>
    public static JsonObject Create(string text, DateTimeOffset typingFrom, DateTimeOffset saved, string? recording, Progress? car)
    {
        var note = new JsonObject
        {
            ["text"] = text.Trim(),
            ["zacatek_psani"] = typingFrom.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            ["ulozeno"] = saved.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            ["zaznam"] = recording,
        };
        if (recording is null || car is null) return note;
        note["zacatek_psani_v_zaznamu_s"] = Math.Round((car.Elapsed - (saved - typingFrom)).TotalSeconds, 1);
        // Values from before a lost connection would pass for current ones.
        if (car.State == RecordingState.Recording)
            note["hodnoty_z_auta"] = new JsonObject(car.Latest.OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => KeyValuePair.Create(v.Key, (JsonNode?)Math.Round(v.Value, 3))));
        return note;
    }
}
