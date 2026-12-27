using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

public sealed record Place(double Latitude, double Longitude, double AccuracyM, DateTimeOffset At);

/// <summary>When and where the car was at each kilometre, so that a fault stored with its mileage finds its day.</summary>
public sealed class RouteLog(Func<Place?> place)
{
    /// <summary>The car's own total mileage; not every control unit gives it.</summary>
    public const string Odometer = "222006";

    readonly List<JsonObject> points = [];
    (TimeSpan At, double Speed)? last;
    double travelled, nextKilometre = 1;

    public double? Mileage { get; private set; }

    /// <summary>True when another kilometre was written down.</summary>
    public bool Speed(TimeSpan at, double kmh)
    {
        // A longer gap is a lost connection; nothing is made up for it.
        if (last is { } l && at - l.At < TimeSpan.FromSeconds(10)) travelled += (l.Speed + kmh) / 2 * (at - l.At).TotalHours;
        last = (at, kmh);
        if (points.Count > 0 && (Mileage is not null || travelled < nextKilometre)) return false;
        while (nextKilometre <= travelled) nextKilometre++;
        Add(at);
        return true;
    }

    public bool Total(TimeSpan at, double km)
    {
        if (Mileage is { } before && km <= before) return false;
        Mileage = km;
        Add(at);
        return true;
    }

    public void Finish(TimeSpan at) { if (points.Count > 0) Add(at); }

    void Add(TimeSpan at)
    {
        var now = DateTimeOffset.Now;
        var here = place();
        points.Add(new JsonObject
        {
            ["time"] = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            ["at_s"] = Math.Round(at.TotalSeconds, 1),
            ["total_km"] = Mileage,
            ["driven_km"] = Math.Round(travelled, 2),
            ["latitude"] = here is null ? null : Math.Round(here.Latitude, 6),
            ["longitude"] = here is null ? null : Math.Round(here.Longitude, 6),
            ["accuracy_m"] = here is null ? null : Math.Round(here.AccuracyM),
            ["position_age_s"] = here is null ? null : Math.Round((now - here.At).TotalSeconds),
        });
    }

    public JsonArray ToJson() => new([.. points.Select(p => p.DeepClone())]);

    public (double From, double To)? Range() =>
        points.Select(p => (double?)p["total_km"]).OfType<double>().ToList() is { Count: > 0 } km ? (km[0], km[^1]) : null;
}
