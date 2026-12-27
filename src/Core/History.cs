using System.Globalization;

namespace ObdLogger;

/// <summary>Values over time, for the charts. One thread writes while the screen reads.</summary>
public sealed class History
{
    readonly Dictionary<string, List<(float At, float Value)>> series = [];
    readonly List<float> marks = [], misfires = [];
    readonly Dictionary<string, double> counters = [];
    float end;

    public float End { get { lock (series) return end; } }

    /// <summary>Everything that was read at least once.</summary>
    public List<string> Names { get { lock (series) return [.. series.Keys]; } }

    public void Add(string name, double at, double value)
    {
        lock (series)
        {
            end = Math.Max(end, (float)at);
            if (name == "note") { marks.Add((float)at); return; }
            if (name.StartsWith("misfires_cylinder_"))
            {
                if (counters.TryGetValue(name, out var before) && value > before) misfires.Add((float)at);
                counters[name] = value;
            }
            if (!series.TryGetValue(name, out var points)) series[name] = points = [];
            points.Add(((float)at, (float)value));
        }
    }

    public (float[] Marks, float[] Misfires) Events(float from, float to)
    {
        lock (series) return ([.. marks.Where(m => m >= from && m <= to)], [.. misfires.Where(m => m >= from && m <= to)]);
    }

    /// <summary>At most two points per slot, the lowest and the highest, so no short peak disappears.</summary>
    public List<(float At, float Value)> Window(string name, float from, float to, int slots)
    {
        lock (series)
        {
            var result = new List<(float, float)>();
            if (!series.TryGetValue(name, out var points) || to <= from) return result;
            var i = FirstAfter(points, from);
            var last = FirstAfter(points, MathF.BitIncrement(to));
            if (last - i <= slots * 2) return points.GetRange(i, last - i);
            while (i < last)
            {
                var slot = (int)((points[i].At - from) / (to - from) * slots);
                var (low, high) = (i, i);
                for (; i < last && (int)((points[i].At - from) / (to - from) * slots) == slot; i++)
                {
                    if (points[i].Value < points[low].Value) low = i;
                    if (points[i].Value > points[high].Value) high = i;
                }
                result.Add(points[Math.Min(low, high)]);
                if (low != high) result.Add(points[Math.Max(low, high)]);
            }
            return result;
        }
    }

    /// <summary>The value read last at or before the moment, unless it is older than the limit.</summary>
    public float? At(string name, float at, float oldest = 60)
    {
        lock (series)
        {
            if (!series.TryGetValue(name, out var points)) return null;
            var i = FirstAfter(points, MathF.BitIncrement(at)) - 1;
            return i >= 0 && at - points[i].At <= oldest ? points[i].Value : null;
        }
    }

    static int FirstAfter(List<(float At, float Value)> points, float at)
    {
        var (low, high) = (0, points.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (points[middle].At < at) low = middle + 1; else high = middle;
        }
        return low;
    }

    /// <summary>Reads back a finished recording.</summary>
    public static (History History, DriveSummary Summary) FromCsv(TextReader reader)
    {
        var history = new History();
        var summary = new DriveSummary();
        var names = new Dictionary<string, string>();
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var c = line.Split(',');
            if (c.Length < 10 || c[8] != "ok" || !double.TryParse(c[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var at)) continue;
            var time = TimeSpan.FromMilliseconds(at);
            if (!names.TryGetValue(c[5], out var name)) names[c[5]] = name = Former.Of(c[5]);
            history.Add(name, at / 1000, value);
            if (name == "note") summary.Mark(time); else summary.Value(name, time, value);
        }
        return (history, summary);
    }
}
