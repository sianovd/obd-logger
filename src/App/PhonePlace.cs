using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.OS;

namespace ObdLogger.App;

/// <summary>Follows the place of the phone during a recording. Without the permission it simply knows none.</summary>
sealed class PhonePlace : Java.Lang.Object, ILocationListener
{
    readonly LocationManager manager;
    volatile Place? last;

    /// <summary>Speed and height at each reading; the exact place is written down only once a kilometre.</summary>
    public Action<string, double, string, string>? Tell;

    public static bool Allowed(Context context) => context.CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) == Permission.Granted;

    public PhonePlace(Context context)
    {
        manager = (LocationManager)context.GetSystemService(Context.LocationService)!;
        if (!Allowed(context) || !manager.AllProviders.Contains(LocationManager.GpsProvider)) return;
        // The first kilometre need not wait for the satellites; the age of the place is written down with it.
        if (manager.GetLastKnownLocation(LocationManager.GpsProvider) is { } known) OnLocationChanged(known);
        manager.RequestLocationUpdates(LocationManager.GpsProvider, 3000, 0, this, Looper.MainLooper);
    }

    public Place? Last => last;

    public void Stop() => manager.RemoveUpdates(this);

    public void OnLocationChanged(Location location)
    {
        if (location.HasSpeed) Tell?.Invoke("gps_speed", location.Speed * 3.6, "km/h", "");
        if (location.HasAltitude) Tell?.Invoke("gps_altitude", location.Altitude, "m", "");
        last = new(location.Latitude, location.Longitude, location.Accuracy, DateTimeOffset.FromUnixTimeMilliseconds(location.Time));
    }
    public void OnProviderDisabled(string provider) { }
    public void OnProviderEnabled(string provider) { }
    public void OnStatusChanged(string? provider, Availability status, Bundle? extras) { }
}
