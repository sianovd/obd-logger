namespace ObdLogger;

/// <summary>The only gate to the adapter: whatever is not listed here cannot be sent.</summary>
public static class CommandGuard
{
    static readonly HashSet<string> Adapter =
        ["ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATM0", "ATSP6", "ATSH7E0", "ATAT1", "ATI", "ATRV",
        // Defaults again, the older protocols of the K-Line, a search for the right one and its number.
        "ATD", "ATSP3", "ATSP4", "ATSP5", "ATSP0", "ATDPN"];

    /// <summary>The makers' identifiers that may be read; each is a read-only request. A profile can add
    /// more of them, but none that is private anywhere or that the check of remainders refuses.</summary>
    static readonly HashSet<string> Makers =
        [.. Profiles.AllValues.Where(v => v.IsMakers).GroupBy(v => v.Id).Where(g => g.Key.StartsWith("22") && g.All(v => !v.Private)).Select(g => g.Key), "2180"];

    public static bool IsAllowed(string command)
    {
        if (Adapter.Contains(command)) return true;
        if (!command.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')) return false;
        // One more digit tells the adapter how many frames to wait for.
        if (!IsReadRequest(command) && !(command.Length % 2 == 1 && command[^1] is >= '1' and <= '4' && IsReadRequest(command[..^1]))) return false;

        // An adapter that resets while receiving loses the start of a command and runs the
        // rest: "0104" (engine load) would become "04" (clear fault codes). So every possible
        // remainder must be harmless too.
        for (var i = 1; i < command.Length; i++)
            if (IsHarmful(command[i..])) return false;
        return true;
    }

    static bool IsReadRequest(string c) =>
        Makers.Contains(c)
        || c is "03" or "07" or "0A"
        || c.StartsWith("01") && c.Length is >= 4 and <= 14 && c.Length % 2 == 0
        || c.StartsWith("02") && c.Length == 6 && c.EndsWith("00")
        || c.StartsWith("06") && c.Length == 4;

    static bool IsHarmful(string rest)
    {
        // The adapter reads an odd last digit as "number of replies to wait for".
        if (rest.Length < 2) return false;
        var bytes = Convert.FromHexString(rest[..(rest.Length / 2 * 2)]);
        if (bytes[0] is 0x04 or 0x08) return true;
        if (bytes.Length == 1) return false;
        return bytes[0] switch
        {
            // Session change: a request is exactly two bytes long, and C0 is Renault's ordinary one.
            0x10 => bytes[1] is <= 0x0F or >= 0x80 and <= 0x8F || bytes.Length == 2 && bytes[1] != 0xC0,
            0x28 => bytes[1] <= 0x05,
            0x11 or 0x14 or 0x27 or 0x2E or 0x2F or 0x30 or 0x31 or 0x34 or 0x35 or 0x36
                or 0x37 or 0x3B or 0x3D or 0x85 => true,
            _ => false,
        };
    }
}
