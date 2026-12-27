namespace ObdLogger.Tests;

public sealed class MirrorTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "mirror-" + Guid.NewGuid().ToString("N"));
    string From => Path.Combine(root, "pamet");
    string To => Path.Combine(root, "flashka");
    readonly Counting target;

    public MirrorTests() { Directory.CreateDirectory(From); target = new(new FolderFiles(To)); }
    public void Dispose() => Directory.Delete(root, true);

    sealed class Counting(ITarget inner) : ITarget
    {
        public readonly List<(string Name, bool Append)> Written = [];
        public IReadOnlyList<string> Names() => inner.Names();
        public long? Length(string name) => inner.Length(name);
        public Stream Read(string name) => inner.Read(name);
        public void Write(string name, bool append, Stream content) { Written.Add((name, append)); inner.Write(name, append, content); }
    }

    void Put(string name, string text) => File.WriteAllText(Path.Combine(From, name), text);
    int Copy(string? only = null) => Mirror.Copy(new FolderFiles(From), target, only, default);
    void Same() { foreach (var f in Directory.GetFiles(From)) Assert.Equal(File.ReadAllText(f), File.ReadAllText(Path.Combine(To, Path.GetFileName(f)))); }

    [Fact]
    public void A_growing_drive_is_only_added_to()
    {
        Put("jizda-1.csv", "aaaa");
        Put("jizda-1.json", "{1}");
        Put("jizda-0.csv", "old");
        Assert.Equal(2, Copy("jizda-1"));
        Put("jizda-1.csv", "aaaabbbb");
        Put("jizda-1.json", "{2}");
        target.Written.Clear();
        Copy("jizda-1");
        Assert.Contains(("jizda-1.csv", true), target.Written);
        Assert.Equal(1, Copy());
        Same();
        Assert.Equal(0, Copy());
    }

    [Fact]
    public void An_end_damaged_by_lost_power_is_written_again()
    {
        Put("jizda-1.csv", new string('a', 9000) + "end");
        Copy();
        File.WriteAllText(Path.Combine(To, "jizda-1.csv"), new string('a', 8000) + new string('\0', 1003));
        Assert.Equal(1, Copy());
        Same();
        // So is one that is longer than it should be.
        File.AppendAllText(Path.Combine(To, "jizda-1.csv"), "more");
        Copy();
        Same();
    }
}
