using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>What the adapter's voltage says about the battery and the alternator. The adapter is
/// no voltmeter and samples a few times a second, so the real dip while starting can be deeper.</summary>
public sealed class BatteryWatch
{
    static readonly TimeSpan Before = TimeSpan.FromSeconds(5), After = TimeSpan.FromSeconds(2), Settling = TimeSpan.FromSeconds(30);
    /// <summary>Below this the starter turns the engine, above it runs.</summary>
    public const double RunningSpeed = 500;

    readonly List<(TimeSpan At, double Volts)> standing = [];
    readonly List<double> charging = [], resting = [];
    readonly JsonArray starts = [];
    JsonObject? start;
    TimeSpan startedAt, stoppedAt;
    double? afterStop;
    bool runs, settled, stood;

    public double? LowestAtStart { get; private set; }
    public double? Charging => Median(charging);
    /// <summary>With the ignition off, so almost nothing draws from the battery.</summary>
    public double? Resting => Median(resting);

    /// <summary>Voltage while the control unit is still silent.</summary>
    public void Rest(double volts) => resting.Add(volts);

    /// <summary>Charge of a resting AGM battery, from the table in Banner's technical guide.</summary>
    public static int? ChargeOf(double volts)
    {
        (double Volts, int Percent)[] table = [(12.25, 50), (12.40, 60), (12.50, 70), (12.65, 80), (12.75, 90), (12.90, 100)];
        if (volts < table[0].Volts) return null;
        for (var i = 1; i < table.Length; i++)
            if (volts < table[i].Volts)
                return (int)Math.Round(table[i - 1].Percent + 10 * (volts - table[i - 1].Volts) / (table[i].Volts - table[i - 1].Volts));
        return 100;
    }

    public void Speed(TimeSpan at, double rpm)
    {
        if (!runs && rpm > RunningSpeed)
        {
            runs = true;
            startedAt = at;
            // A recording begun with the engine running has seen no start.
            if (!stood) return;
            var dip = standing.Where(v => at - v.At <= Before).Select(v => v.Volts).ToList();
            LowestAtStart = dip.Count > 0 ? dip.Min() : null;
            starts.Add(start = new JsonObject
            {
                ["cas_s"] = Math.Round(at.TotalSeconds, 1),
                ["pred_startem_V"] = Median([.. standing.Where(v => at - v.At > Before).Select(v => v.Volts)]),
                ["nejmene_pri_startu_V"] = LowestAtStart,
                ["pocet_mereni"] = dip.Count,
            });
        }
        else if (rpm == 0) stood = true;
        if (runs && rpm == 0)
        {
            runs = settled = false;
            stoppedAt = at;
            standing.Clear();
        }
    }

    public void Voltage(TimeSpan at, double volts)
    {
        if (!runs)
        {
            standing.Add((at, volts));
            // One reading a while after the stop; later ones could already be the next start.
            if (settled || startedAt == TimeSpan.Zero || at - stoppedAt < Settling) return;
            settled = true;
            afterStop = volts;
        }
        else if (at - startedAt <= After && start is not null)
        {
            LowestAtStart = Math.Min(LowestAtStart ?? volts, volts);
            start["nejmene_pri_startu_V"] = LowestAtStart;
        }
        else if (at - startedAt > Settling) charging.Add(volts);
    }

    public JsonObject Summary() => new()
    {
        ["starty"] = starts.DeepClone(),
        ["klid_vypnute_zapalovani_V"] = Resting,
        ["dobijeni_V"] = Charging,
        ["po_zhasnuti_V"] = afterStop,
        ["poznamka"] = "Meri adapter v zasuvce, ne primo na baterii. Starty a po zhasnuti: zapnute zapalovani.",
    };

    static double? Median(List<double> values) => values.Count == 0 ? null : values.Order().ElementAt(values.Count / 2);
}
