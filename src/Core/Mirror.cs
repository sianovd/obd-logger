namespace ObdLogger;

/// <summary>A place with files of the application.</summary>
public interface IFiles
{
    IReadOnlyList<string> Names();
    /// <returns>Size in bytes, or null without such a file.</returns>
    long? Length(string name);
    Stream Read(string name);
}

public interface ITarget : IFiles
{
    /// <summary>Must not return before the content is really on the drive: the power may go a moment later.</summary>
    void Write(string name, bool append, Stream content);
}

/// <summary>
/// Keeps a copy on a flash drive. The device's own memory stays the first place, so a drive that is missing, pulled out
/// or damaged costs nothing; what it lacks is added next time.
/// </summary>
public static class Mirror
{
    const int Tail = 4096;

    /// <param name="only">Start of the names to look at, for a recording that is still growing; null compares everything.</param>
    /// <returns>Number of files that were written.</returns>
    public static int Copy(IFiles from, ITarget to, string? only, CancellationToken stop)
    {
        var written = 0;
        foreach (var name in from.Names().Where(n => only is null || n.StartsWith(only, StringComparison.Ordinal)).OrderDescending(StringComparer.Ordinal))
        {
            stop.ThrowIfCancellationRequested();
            if (Bring(from, to, name, only is null)) written++;
        }
        return written;
    }

    static bool Bring(IFiles from, ITarget to, string name, bool check)
    {
        if (from.Length(name) is not { } all) return false;
        var have = to.Length(name);
        // Only the tables of values grow at their end; the rest is small and changes inside.
        if (!name.EndsWith(".csv", StringComparison.Ordinal))
        {
            using var source = from.Read(name);
            var text = Bytes(source);
            if (have == text.Length)
                using (var old = to.Read(name)) if (Bytes(old).AsSpan().SequenceEqual(text)) return false;
            to.Write(name, false, new MemoryStream(text));
            return true;
        }
        var append = have > 0 && have <= all && (!check || SameEnd(from, to, name, have.Value));
        if (append && have == all) return false;
        using var content = from.Read(name);
        if (append) content.Seek(have!.Value, SeekOrigin.Begin);
        to.Write(name, append, content);
        return true;
    }

    /// <summary>A drive that lost power may keep the size of a file and not its end.</summary>
    static bool SameEnd(IFiles from, IFiles to, string name, long length)
    {
        var size = (int)Math.Min(Tail, length);
        byte[] a = new byte[size], b = new byte[size];
        using (var one = from.Read(name)) { one.Seek(length - size, SeekOrigin.Begin); one.ReadExactly(a); }
        using (var two = to.Read(name)) { two.Seek(length - size, SeekOrigin.Begin); two.ReadExactly(b); }
        return a.AsSpan().SequenceEqual(b);
    }

    static byte[] Bytes(Stream s)
    {
        var all = new MemoryStream();
        s.CopyTo(all);
        return all.ToArray();
    }
}

/// <summary>Files in an ordinary folder.</summary>
public sealed class FolderFiles(string folder) : ITarget
{
    public IReadOnlyList<string> Names() => Directory.Exists(folder) ? [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f))] : [];
    public long? Length(string name) => new FileInfo(Path.Combine(folder, name)) is { Exists: true } f ? f.Length : null;
    public Stream Read(string name) => new FileStream(Path.Combine(folder, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    public void Write(string name, bool append, Stream content)
    {
        Directory.CreateDirectory(folder);
        using var file = new FileStream(Path.Combine(folder, name), append ? FileMode.Append : FileMode.Create, FileAccess.Write);
        content.CopyTo(file);
        file.Flush(true);
    }
}
