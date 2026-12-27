using Android.Content;
using Android.OS;
using Android.OS.Storage;
using Android.Provider;

namespace ObdLogger.App;

/// <summary>The copy of all drives on a flash drive, which the owner takes to the computer.</summary>
static class Flash
{
    public const string Folder = "Dacia";
    const string Target = "flash", NameKey = "flash_name";
    static readonly SemaphoreSlim one = new(1);

    /// <summary>How the copy is doing, in words for the owner.</summary>
    public static string State { get; private set; } = "";
    public static bool Chosen(Context c) => RecordingService.Settings(c).GetString(Target, null) is not null;
    public static string Name(Context c) => RecordingService.Settings(c).GetString(NameKey, null) ?? Say.It("flash drive");

    public static void Choose(Context c, string? place, string? name)
    {
        RecordingService.Settings(c).Edit()!.PutString(Target, place)!.PutString(NameKey, name)!.Apply();
        State = place is null ? "" : Say.It("Copying…");
    }

    /// <summary>Copies what the flash drive lacks. Never throws: a recording must not notice a missing drive.</summary>
    public static async Task<bool> CopyAsync(Context c, string? only = null)
    {
        if (RecordingService.Settings(c).GetString(Target, null) is not { } place) return true;
        await one.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                ITarget to;
                try { to = place.StartsWith('/') ? ByPath(place) : new TreeFiles(c, Android.Net.Uri.Parse(place)!); }
                catch (Exception)
                {
                    State = Say.It("The flash drive is not plugged in now. The drives are in the memory and will be copied once you plug it in.");
                    return false;
                }
                try
                {
                    Mirror.Copy(new Downloads(c), to, only, default);
                    State = Say.With($"Everything is on it, last copied at {DateTime.Now:H:mm}.");
                    return true;
                }
                catch (Exception e)
                {
                    State = Say.With($"Copying failed, the drives stay in the memory: {e.Message}");
                    return false;
                }
            });
        }
        finally { one.Release(); }
    }

    static ITarget ByPath(string folder) => Directory.Exists(Path.GetDirectoryName(folder)) ? new FolderFiles(folder) : throw new IOException(Say.It("it is missing"));

    /// <summary>Drives that are plugged in, the way the system lists them.</summary>
    public static List<StorageVolume> Volumes(Context c) =>
        [.. ((StorageManager)c.GetSystemService(Context.StorageService)!).StorageVolumes.Where(v => v.IsRemovable && v.State == Android.OS.Environment.MediaMounted)];

    /// <summary>A place on a plugged drive that can be written to without asking. Car radios usually allow it, phones do not.</summary>
    public static (string Folder, string Name)? Open(Context c)
    {
        var volumes = Volumes(c);
        var places = volumes.Select(v => (Path: PathOf(v), Name: v.GetDescription(c) ?? Say.It("flash drive"))).ToList();
        try { places.AddRange(Directory.GetDirectories("/storage").Where(d => Path.GetFileName(d) is not ("emulated" or "self")).Select(d => ((string?)d, Say.It("flash drive")))); }
        catch (Exception) { }
        foreach (var (path, name) in places) if (path is not null && Writable(Path.Combine(path, Folder))) return (Path.Combine(path, Folder), name);
        return null;
    }

    /// <summary>The application's own folder on the drive needs no consent, only it lies deep and goes with the application.</summary>
    public static (string Folder, string Name)? Own(Context c) =>
        c.GetExternalFilesDirs(null)?.Skip(1).Where(d => d is not null).Select(d => Path.Combine(d.AbsolutePath, Folder)).Where(Writable)
            .Select(f => ((string, string)?)(f, Say.It("flash drive"))).FirstOrDefault();

    static string? PathOf(StorageVolume v)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) return v.Directory?.AbsolutePath;
        try { return v.Class.GetMethod("getPath").Invoke(v)?.ToString(); }
        catch (Exception) { return v.Uuid is { } id ? $"/storage/{id}" : null; }
    }

    static bool Writable(string folder)
    {
        var probe = Path.Combine(folder, "probe.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch (Exception) { return false; }
    }
}

/// <summary>A folder the owner allowed in the system's own window.</summary>
sealed class TreeFiles : ITarget
{
    // A type the system knows would make it add an ending of its own to some names.
    const string Plain = "application/octet-stream";
    readonly ContentResolver resolver;
    readonly Android.Net.Uri tree, folder;
    readonly Dictionary<string, (string Id, long Bytes)> files;

    public TreeFiles(Context c, Android.Net.Uri tree)
    {
        (resolver, this.tree) = (c.ContentResolver!, tree);
        var root = DocumentsContract.GetTreeDocumentId(tree)!;
        if (!root.EndsWith("/" + Flash.Folder, StringComparison.Ordinal) && !root.EndsWith(":" + Flash.Folder, StringComparison.Ordinal))
        {
            var inside = List(root);
            root = inside.TryGetValue(Flash.Folder, out var known) ? known.Id
                : DocumentsContract.GetDocumentId(DocumentsContract.CreateDocument(resolver, Uri(root), DocumentsContract.Document.MimeTypeDir!, Flash.Folder)
                    ?? throw new IOException(Say.It("the folder cannot be created")))!;
        }
        folder = Uri(root);
        files = List(root);
    }

    Android.Net.Uri Uri(string id) => DocumentsContract.BuildDocumentUriUsingTree(tree, id)!;

    Dictionary<string, (string Id, long Bytes)> List(string id)
    {
        var found = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
        using var cursor = resolver.Query(DocumentsContract.BuildChildDocumentsUriUsingTree(tree, id)!, ["document_id", "_display_name", "_size"], null, null, null)
            ?? throw new IOException(Say.It("the flash drive is missing"));
        while (cursor.MoveToNext()) found[cursor.GetString(1)!] = (cursor.GetString(0)!, cursor.IsNull(2) ? 0 : cursor.GetLong(2));
        return found;
    }

    public IReadOnlyList<string> Names() => [.. files.Keys];
    public long? Length(string name) => files.TryGetValue(name, out var f) ? f.Bytes : null;
    public Stream Read(string name) => Descriptors.Open(resolver, Uri(files[name].Id));

    public void Write(string name, bool append, Stream content)
    {
        var id = files.TryGetValue(name, out var known) ? known.Id
            : DocumentsContract.GetDocumentId(DocumentsContract.CreateDocument(resolver, folder, Plain, name) ?? throw new IOException(Say.With($"{name} cannot be created")))!;
        using var file = resolver.OpenFileDescriptor(Uri(id), append ? "wa" : "rwt") ?? throw new IOException(Say.With($"{name} cannot be opened"));
        using var stream = new Java.IO.FileOutputStream(file.FileDescriptor);
        var buffer = new byte[64 * 1024];
        for (int n; (n = content.Read(buffer)) > 0;) stream.Write(buffer, 0, n);
        file.FileDescriptor!.Sync();
        files[name] = (id, file.StatSize);
    }
}

static class Descriptors
{
    /// <summary>The usual stream of the system cannot jump to a place inside the file.</summary>
    public static Stream Open(ContentResolver resolver, Android.Net.Uri uri)
    {
        var file = resolver.OpenFileDescriptor(uri, "r") ?? throw new IOException(Say.It("the file cannot be opened"));
        return new Seekable(file);
    }

    sealed class Seekable(ParcelFileDescriptor file) : Stream
    {
        readonly Java.IO.FileInputStream input = new(file.FileDescriptor);
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => file.StatSize;
        public override long Position { get => input.Channel!.Position(); set => input.Channel!.Position(value); }
        public override int Read(byte[] buffer, int offset, int count) => count == 0 ? 0 : Math.Max(0, input.Read(buffer, offset, count));
        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { input.Close(); file.Close(); } base.Dispose(disposing); }
    }
}
