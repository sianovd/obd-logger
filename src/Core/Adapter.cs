using System.Globalization;
using System.Text;

namespace ObdLogger;

/// <summary>What a recording and a check of the values both do with the adapter.</summary>
static class Adapter
{
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(2);
    static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(8);

    /// <summary>The adapter's own search goes through all protocols, the slow ones included.</summary>
    static readonly TimeSpan WideSearchTimeout = TimeSpan.FromSeconds(25);
    const string Can = "6", Search = "0";

    /// <summary>Resets and sets up the adapter; returns its own description.</summary>
    public static async Task<string> SetUpAsync(ElmChannel elm, string protocol, CancellationToken stop)
    {
        var version = Clean(await elm.SendAsync("ATZ", TimeSpan.FromSeconds(5), stop));
        await SetProtocolAsync(elm, protocol, stop);
        return version;
    }

    static async Task SetProtocolAsync(ElmChannel elm, string protocol, CancellationToken stop)
    {
        // The address of the engine is a matter of CAN; the K-Line has its own, which the adapter knows.
        string[] address = protocol == Can ? ["ATSH7E0"] : [];
        foreach (var command in (string[])["ATE0", "ATL0", "ATS0", "ATH1", "ATM0", "ATSP" + protocol, .. address, "ATAT1"])
        {
            var reply = await elm.SendAsync(command, TimeSpan.FromSeconds(5), stop);
            if (reply is null || !reply.Contains("OK")) throw new LinkLostException($"The adapter refused {command}: {Clean(reply)}");
        }
        elm.Bus = protocol is Can or Search ? Bus.Can : Bus.KLine;
    }

    /// <summary>
    /// Asks until some control unit answers, which it does once the ignition is on. The protocols of the car
    /// that is expected are tried most often, those of the owner's other cars in between.
    /// </summary>
    /// <param name="silent">Called after every unanswered try.</param>
    /// <returns>The protocol that worked and the unit's answer to 0100.</returns>
    public static async Task<(string Protocol, ElmReply Reply)> WaitForCarAsync(ElmChannel elm, IReadOnlyList<string> expected, IReadOnlyList<string> others,
        Func<Task>? silent, CancellationToken stop)
    {
        var set = expected[0];
        string[] turns = [.. expected, .. expected, .. others.Except(expected)];
        for (var i = 0; ; i++)
        {
            var protocol = turns[i % turns.Length];
            if (protocol != set)
            {
                // Without the return to defaults the address meant for CAN would stay on the K-Line.
                await elm.SendAsync("ATD", TimeSpan.FromSeconds(5), stop);
                await SetProtocolAsync(elm, protocol, stop);
                set = protocol;
            }
            var reply = await AskAsync(elm, "0100", stop, protocol == Search ? WideSearchTimeout : SearchTimeout);
            if (protocol == Search && reply.Status is not (ReplyStatus.NoData or ReplyStatus.Timeout or ReplyStatus.AdapterReset))
            {
                // The adapter now stands on the right one; asked by its number, it shows how to read the replies.
                var found = Clean(await elm.SendAsync("ATDPN", ReplyTimeout, stop)).TrimStart('A');
                if (found is Can or "3" or "4" or "5") { turns = [found]; i = -1; continue; }
                throw new LinkLostException($"The car uses protocol {found}, which is not supported.");
            }
            if (reply.Status == ReplyStatus.Ok) return (set, reply);
            if (reply.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted.");
            if (silent is not null) await silent();
            await Task.Delay(TimeSpan.FromSeconds(1), stop);
        }
    }

    /// <summary>Common values the unit says it has, from its own bitmaps.</summary>
    public static async Task<HashSet<string>> SupportedAsync(ElmChannel elm, ElmReply first, int last, List<string> bitmaps, CancellationToken stop)
    {
        var supported = new HashSet<string>();
        var reply = first;
        for (var start = 0; ; start += 0x20)
        {
            bitmaps.Add($"01{start:X2}: {Describe(reply)}");
            if (reply.Status != ReplyStatus.Ok || reply.Payload.Length < 6) break;
            foreach (var id in Signals.Supported(start, reply.Payload.AsSpan(2, 4))) supported.Add(id.ToString("X2"));
            if (start == last || !supported.Contains((start + 0x20).ToString("X2"))) break;
            reply = await AskAsync(elm, $"01{start + 0x20:X2}", stop);
        }
        return supported;
    }

    public static async Task<(double? Volts, string Text)> VoltageAsync(ElmChannel elm, CancellationToken stop)
    {
        var text = Clean(await elm.SendAsync("ATRV", ReplyTimeout, stop));
        return (double.TryParse(text.TrimEnd('V', 'v'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null, text);
    }

    public static async Task<ElmReply> AskAsync(ElmChannel elm, string command, CancellationToken stop, TimeSpan? timeout = null) =>
        ElmReply.Parse(await elm.SendAsync(command, timeout ?? ReplyTimeout, stop), Convert.ToByte(command[..2], 16), elm.Bus);

    public static string Describe(ElmReply reply) => reply.Status switch
    {
        ReplyStatus.Ok => Convert.ToHexString(reply.Payload),
        ReplyStatus.Refused => $"odmitnuto, kod {reply.RefusalCode:X2}",
        ReplyStatus.NoData => "bez odpovedi",
        _ => $"{reply.Status} {reply.Raw}",
    };

    public static string Clean(string? text) =>
        new StringBuilder(text ?? "").Replace('\r', ' ').Replace('\n', ' ').ToString().Trim();
}
