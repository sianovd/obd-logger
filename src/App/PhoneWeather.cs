using System.Globalization;
using System.Text.Json.Nodes;
using Android.Content;
using Android.Content.PM;
using Android.Locations;

namespace ObdLogger.App;

/// <summary>Place of the phone and the weather around it. Without internet it leaves a note that is completed later.</summary>
static class PhoneWeather
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    const string Waiting = "waiting for internet";

    public static bool IsWaiting(JsonObject weather) => (string?)weather["state"] == Waiting;

    public static async Task<JsonObject> FindAsync(Context context, CancellationToken stop)
    {
        if (context.CheckSelfPermission(Android.Manifest.Permission.AccessCoarseLocation) != Permission.Granted)
            return new JsonObject { ["state"] = "position not allowed" };
        var now = DateTime.UtcNow;
        if (await LocateAsync(context, false, stop) is not { } place) return new JsonObject { ["state"] = "position not found" };

        var waiting = WaitingAt(place, now);
        ServiceBook.RememberPlace(context, place.Latitude, place.Longitude);
        while (true)
        {
            if (await FetchAsync(waiting, stop) is { } found) return found;
            try { await Task.Delay(TimeSpan.FromMinutes(1), stop); }
            catch (OperationCanceledException) { return waiting; }
        }
    }

    /// <summary>A weather report still to be fetched; the place in it is rounded to about 10 km.</summary>
    static JsonObject WaitingAt(Location place, DateTime utc) => new()
    {
        ["state"] = Waiting,
        ["latitude"] = Math.Round(place.Latitude, 1),
        ["longitude"] = Math.Round(place.Longitude, 1),
        ["time_utc"] = utc.ToString("O", CultureInfo.InvariantCulture),
    };

    /// <summary>Adds the exact place, which stays in the phone, and the weather to a note.</summary>
    public static async Task DescribeAsync(Context context, JsonObject note)
    {
        var now = DateTime.UtcNow;
        var allowed = context.CheckSelfPermission(Android.Manifest.Permission.AccessCoarseLocation) == Permission.Granted;
        if (!allowed || await LocateAsync(context, true, default) is not { } place)
        {
            note["position"] = new JsonObject { ["state"] = allowed ? "not found" : "not allowed" };
            return;
        }
        note["position"] = new JsonObject
        {
            ["latitude"] = Math.Round(place.Latitude, 6),
            ["longitude"] = Math.Round(place.Longitude, 6),
            ["accuracy_m"] = Math.Round(place.Accuracy),
            ["altitude_m"] = place.HasAltitude ? Math.Round(place.Altitude) : null,
            ["age_s"] = Math.Round((Java.Lang.JavaSystem.CurrentTimeMillis() - place.Time) / 1000.0),
        };
        var waiting = WaitingAt(place, now);
        note["weather"] = await FetchAsync(waiting, default) ?? waiting;
    }

    public static async Task<JsonObject?> FetchAsync(JsonObject waiting, CancellationToken stop)
    {
        try
        {
            var time = DateTime.Parse((string)waiting["time_utc"]!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var url = Weather.Url((double)waiting["latitude"]!, (double)waiting["longitude"]!, time);
            return Weather.Summarize(await Http.GetStringAsync(url, stop), time);
        }
        catch (Exception) { return null; }
    }

    public static async Task<double?> WeekAheadAsync(double latitude, double longitude)
    {
        try { return Weather.WeekMean(await Http.GetStringAsync(Weather.WeekUrl(latitude, longitude))); }
        catch (Exception) { return null; }
    }

    static async Task<Location?> LocateAsync(Context context, bool here, CancellationToken stop)
    {
        var manager = (LocationManager)context.GetSystemService(Context.LocationService)!;
        Location? last = null;
        // With only the approximate permission Android blurs every provider's answer by itself.
        foreach (var provider in manager.GetProviders(true))
            if (manager.GetLastKnownLocation(provider) is { } known && (last is null || known.Time > last.Time)) last = known;
        // Weather does with an hour-old place, a note needs the present one.
        var usable = (here ? TimeSpan.FromSeconds(10) : TimeSpan.FromHours(1)).TotalMilliseconds;
        if (last is not null && Java.Lang.JavaSystem.CurrentTimeMillis() - last.Time < usable) return last;

        string[] sources = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? [LocationManager.FusedProvider, LocationManager.NetworkProvider, LocationManager.GpsProvider]
            : [LocationManager.NetworkProvider, LocationManager.GpsProvider];
        var source = sources.FirstOrDefault(manager.IsProviderEnabled);
        if (source is null) return last;
        var result = new TaskCompletionSource<Location?>();
        using var old = new OldReceiver(result);
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) manager.RequestSingleUpdate(source, old, Android.OS.Looper.MainLooper);
        else manager.GetCurrentLocation(source, new LocationRequest.Builder(0).SetQuality(here ? 100 : 102)!.Build()!, null, context.MainExecutor!, new Receiver(result));
        try { return await result.Task.WaitAsync(here ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(2), stop) ?? last; }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return last; }
        finally { manager.RemoveUpdates(old); }
    }

    sealed class OldReceiver(TaskCompletionSource<Location?> result) : Java.Lang.Object, ILocationListener
    {
        public void OnLocationChanged(Location location) => result.TrySetResult(location);
        public void OnProviderDisabled(string provider) { }
        public void OnProviderEnabled(string provider) { }
        public void OnStatusChanged(string? provider, Availability status, Android.OS.Bundle? extras) { }
    }

    sealed class Receiver(TaskCompletionSource<Location?> result) : Java.Lang.Object, Java.Util.Functions.IConsumer
    {
        public void Accept(Java.Lang.Object? location) => result.TrySetResult(location as Location);
    }
}
