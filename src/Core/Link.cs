using System.Text;
using System.Threading.Channels;

namespace ObdLogger;

/// <summary>A byte connection to the adapter. Incoming completes when the connection is gone.</summary>
public interface ILink : IDisposable
{
    Task WriteAsync(byte[] data);
    ChannelReader<byte[]> Incoming { get; }
}

public sealed class LinkLostException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Sends one command at a time and never writes before the adapter shows its prompt.</summary>
public sealed class ElmChannel(ILink link)
{
    static readonly TimeSpan PromptRecovery = TimeSpan.FromSeconds(2);
    static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(200);

    /// <summary>What the replies look like; changes with the protocol the adapter is set to.</summary>
    public Bus Bus { get; set; } = Bus.Can;

    /// <summary>Reply text without the prompt, or null when the adapter did not answer in time.</summary>
    public async Task<string?> SendAsync(string command, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!CommandGuard.IsAllowed(command))
            throw new InvalidOperationException($"Command {command} is not on the allowed list.");
        ct.ThrowIfCancellationRequested();

        while (link.Incoming.TryRead(out _)) { }
        await WriteAsync(command + "\r");
        var reply = await ReadToPromptAsync(timeout);
        if (reply is not null) return reply;

        // A busy adapter swallows the first character it gets, so a bare return is sent and
        // the prompt awaited; an idle one repeats the last command, which is always a read.
        await WriteAsync("\r");
        if (await ReadToPromptAsync(PromptRecovery) is null)
            throw new LinkLostException("The adapter stopped answering.");
        while (await ReadChunkAsync(Quiet) is not null) { }
        return null;
    }

    async Task WriteAsync(string text)
    {
        try { await link.WriteAsync(Encoding.ASCII.GetBytes(text)).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception e) when (e is not LinkLostException) { throw new LinkLostException("Writing failed.", e); }
    }

    async Task<string?> ReadToPromptAsync(TimeSpan timeout)
    {
        var text = new StringBuilder();
        var end = DateTime.UtcNow + timeout;
        while (true)
        {
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            var chunk = await ReadChunkAsync(left);
            if (chunk is null) return null;
            text.Append(chunk.Replace("\0", ""));
            var prompt = text.ToString().LastIndexOf('>');
            if (prompt >= 0) return text.ToString(0, prompt);
        }
    }

    async Task<string?> ReadChunkAsync(TimeSpan timeout)
    {
        using var timer = new CancellationTokenSource(timeout);
        try { return Encoding.ASCII.GetString(await link.Incoming.ReadAsync(timer.Token)); }
        catch (OperationCanceledException) { return null; }
        catch (ChannelClosedException e) { throw new LinkLostException("The connection closed.", e); }
    }
}
