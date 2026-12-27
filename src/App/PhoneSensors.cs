using System.Globalization;
using Android.Content;
using Android.Hardware;
using Android.Runtime;

namespace ObdLogger.App;

/// <summary>
/// What the device itself feels during a drive: jerks and shaking, and the pressure of the outside air. The control unit does not
/// know them. A device without the sensors, such as a car radio, records nothing.
/// </summary>
sealed class PhoneSensors : Java.Lang.Object, ISensorEventListener
{
    const long Second = 1_000_000_000;
    readonly SensorManager manager;
    readonly Action<string, double, string, string> tell;
    readonly List<(double X, double Y, double Z)> shaking = [];
    long began, pressureTold;

    public PhoneSensors(Context context, Action<string, double, string, string> tell)
    {
        this.tell = tell;
        manager = (SensorManager)context.GetSystemService(Context.SensorService)!;
        // Fifty times a second shows both a jerk of the car and an engine that runs unevenly at idle.
        if (manager.GetDefaultSensor(SensorType.Accelerometer) is { } motion) manager.RegisterListener(this, motion, SensorDelay.Game);
        if (manager.GetDefaultSensor(SensorType.Pressure) is { } air) manager.RegisterListener(this, air, SensorDelay.Normal);
    }

    public void Stop() => manager.UnregisterListener(this);

    public void OnSensorChanged(SensorEvent? e)
    {
        if (e?.Values is not { } v) return;
        if (e.Sensor?.Type == SensorType.Pressure)
        {
            if (e.Timestamp - pressureTold < 5 * Second) return;
            pressureTold = e.Timestamp;
            tell("tlak_vzduchu_telefon", v[0], "hPa", "");
            return;
        }
        if (shaking.Count == 0) began = e.Timestamp;
        shaking.Add((v[0], v[1], v[2]));
        if (e.Timestamp - began < Second) return;
        var (x, y, z) = (shaking.Average(s => s.X), shaking.Average(s => s.Y), shaking.Average(s => s.Z));
        var strength = Math.Sqrt(shaking.Average(s => (s.X - x) * (s.X - x) + (s.Y - y) * (s.Y - y) + (s.Z - z) * (s.Z - z)));
        // Every sample is kept, in centimetres per second squared: nobody knows today what will be looked for in them.
        tell("otresy", strength, "m/s2", string.Join(' ', shaking.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.X * 100:0};{s.Y * 100:0};{s.Z * 100:0}"))));
        shaking.Clear();
    }

    public void OnAccuracyChanged(Sensor? sensor, [GeneratedEnum] SensorStatus accuracy) { }
}
