namespace ObdLogger;

/// <summary>Extra values share a fixed part of the time, one after another.</summary>
public enum Speed { Fast, Medium, Slow, Extra }

/// <param name="Id">Hexadecimal identifier as sent: two digits for mode 01, six for the maker's own.</param>
/// <param name="Length">Data bytes in the reply.</param>
public sealed record Signal(string Id, string Name, string Unit, int Length, Speed Speed, Func<byte[], double> Decode)
{
    public bool IsMakers => Id.Length == 6;
}

public static class Signals
{
    /// <summary>
    /// One request for the whole group, in an order CommandGuard accepts, or null when the values
    /// have to be read one by one.
    /// </summary>
    public static List<Signal>? JoinableOrder(IReadOnlyList<Signal> group, string suffix = "")
    {
        return Extend([], [.. group]);

        List<Signal>? Extend(List<Signal> order, List<Signal> rest)
        {
            if (rest.Count == 0) return CommandGuard.IsAllowed(StandardCommand(order) + suffix) ? order : null;
            foreach (var next in rest)
                if (Extend([.. order, next], [.. rest.Where(s => s != next)]) is { } found) return found;
            return null;
        }
    }

    public static string StandardCommand(IEnumerable<Signal> signals) => "01" + string.Concat(signals.Select(s => s.Id));

    /// <summary>How many frames the reply to these mode 01 values takes.</summary>
    public static int Frames(IEnumerable<Signal> signals)
    {
        var bytes = 1 + signals.Sum(s => 1 + s.Length);
        return bytes <= 7 ? 1 : 1 + (bytes - 6 + 6) / 7;
    }

    /// <summary>Values of a mode 01 reply keyed by identifier, or null when it does not match the request.</summary>
    public static Dictionary<string, double>? DecodeStandard(byte[] payload, IReadOnlyList<Signal> requested)
    {
        var values = new Dictionary<string, double>();
        var at = 1;
        while (at < payload.Length && values.Count < requested.Count)
        {
            var id = payload[at].ToString("X2");
            var signal = requested.FirstOrDefault(s => s.Id == id);
            if (signal is null || at + 1 + signal.Length > payload.Length) return null;
            values[id] = signal.Decode(payload[(at + 1)..(at + 1 + signal.Length)]);
            at += 1 + signal.Length;
        }
        return values;
    }

    public static double? DecodeMakers(byte[] payload, Signal signal)
    {
        var id = Convert.FromHexString(signal.Id);
        if (payload.Length < 3 + signal.Length || payload[1] != id[1] || payload[2] != id[2]) return null;
        return signal.Decode(payload[3..(3 + signal.Length)]);
    }

    /// <summary>Identifiers in a "what do you support" bitmap, which starts right after its own base.</summary>
    public static IEnumerable<int> Supported(int start, ReadOnlySpan<byte> bits)
    {
        var found = new List<int>();
        for (var i = 0; i < 32 && i / 8 < bits.Length; i++)
            if ((bits[i / 8] & 0x80 >> i % 8) != 0) found.Add(start + 1 + i);
        return found;
    }

    public static string FaultCode(byte high, byte low) => $"{"PCBU"[high >> 6]}{high >> 4 & 3}{high & 15:X}{low:X2}";
}
