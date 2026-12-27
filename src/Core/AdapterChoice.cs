namespace ObdLogger;

public sealed record PairedDevice(string Name, string Address);

/// <summary>Finds the diagnostic adapter among the phone's paired devices without asking.</summary>
public static class AdapterChoice
{
    /// <summary>Talks to the device, so that anything but an adapter is refused.</summary>
    /// <returns>What the adapter says it is.</returns>
    public static Task<string> TryAsync(ILink link, Garage garage, CancellationToken stop) =>
        Adapter.SetUpAsync(new ElmChannel(link), garage.Expected.Protocols[0], stop);

    static readonly string[] Known = ["OBD", "ELM", "KONNWEI", "KW9", "VLINK", "V-LINK", "VGATE", "ICAR", "IOS-VLINK", "ANDROID-VLINK"];

    /// <summary>Devices worth trying, the one that worked last first; headphones and watches are never touched.</summary>
    public static List<PairedDevice> Candidates(IEnumerable<PairedDevice> paired, string? lastAddress) =>
        [.. paired.Where(d => d.Address == lastAddress || Known.Any(k => d.Name.Contains(k, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(d => d.Address == lastAddress).ThenBy(d => d.Name, StringComparer.Ordinal)];
}
