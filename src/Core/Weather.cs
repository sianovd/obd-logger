using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>Weather at the start of a recording and over the day before it (Open-Meteo).</summary>
public static class Weather
{
    /// <summary>One decimal is roughly ten kilometres, so the service never learns the address.</summary>
    public static string Url(double latitude, double longitude, DateTime utc) => string.Create(CultureInfo.InvariantCulture,
        $"https://api.open-meteo.com/v1/forecast?latitude={latitude:0.0}&longitude={longitude:0.0}&hourly=temperature_2m,relative_humidity_2m,precipitation&start_date={utc.AddDays(-1):yyyy-MM-dd}&end_date={utc:yyyy-MM-dd}&timezone=UTC");

    public static string WeekUrl(double latitude, double longitude) => string.Create(CultureInfo.InvariantCulture,
        $"https://api.open-meteo.com/v1/forecast?latitude={latitude:0.0}&longitude={longitude:0.0}&daily=temperature_2m_mean&forecast_days=7&timezone=auto");

    public static double? WeekMean(string json)
    {
        try { return JsonNode.Parse(json)!["daily"]!["temperature_2m_mean"]!.AsArray().Select(t => (double?)t).Average(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or NullReferenceException or FormatException or InvalidOperationException) { return null; }
    }

    /// <summary>Null when the answer does not cover the time of the recording.</summary>
    public static JsonObject? Summarize(string json, DateTime utc)
    {
        try
        {
            var hourly = JsonNode.Parse(json)!["hourly"]!;
            var times = hourly["time"]!.AsArray().Select(t => DateTime.Parse((string)t!, CultureInfo.InvariantCulture)).ToList();
            var now = times.FindLastIndex(t => t <= utc);
            if (now < 0 || utc - times[now] >= TimeSpan.FromHours(1)) return null;
            double? At(string name, int i) => (double?)hourly[name]!.AsArray()[i];
            var rain = Enumerable.Range(0, now + 1).Where(i => times[i] > utc.AddHours(-24)).Select(i => At("precipitation", i)).ToList();
            return new JsonObject
            {
                ["hour_utc"] = times[now].ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture),
                ["temperature_C"] = At("temperature_2m", now),
                ["humidity_percent"] = At("relative_humidity_2m", now),
                ["precipitation_mm"] = At("precipitation", now),
                ["precipitation_24h_mm"] = rain.Contains(null) ? null : Math.Round(rain.Sum()!.Value, 1),
                ["source"] = "open-meteo.com, model of an area of about 10 km",
            };
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or NullReferenceException or FormatException
            or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }
}
