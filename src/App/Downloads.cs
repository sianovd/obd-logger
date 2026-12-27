using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Android.Content;
using Android.Provider;

namespace ObdLogger.App;

sealed record SavedRecording(string Name, long Bytes);
sealed record SavedNote(string Name, string Text);

/// <summary>Files in the phone's Download/Dacia folder, visible to the owner without the application.</summary>
sealed class Downloads(Context context) : IRecordingStore, IFiles
{
    const string Folder = "Download/Dacia/";
    readonly ContentResolver resolver = context.ContentResolver!;

    /// <summary>Up to Android 9 the shared folder is known by the path of its files.</summary>
    static bool ByPath => !OperatingSystem.IsAndroidVersionAtLeast(29);
    static Android.Net.Uri Collection => OperatingSystem.IsAndroidVersionAtLeast(29)
        ? MediaStore.Downloads.ExternalContentUri! : MediaStore.Files.GetContentUri("external")!;
    static string OldFolder => Path.Combine(Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryDownloads)!.AbsolutePath, "Dacia");

    public Stream CreateCsv(string name) => new Lasting(resolver.OpenFileDescriptor(Create(name + ".csv", "text/csv"), "w")!);

    public bool Exists(string name) => Find(name + ".csv") is not null;

    public void WriteInfo(string name, string json)
    {
        var uri = Find(name + ".json") ?? Create(name + ".json", "application/json");
        using var file = resolver.OpenFileDescriptor(uri, "rwt")!;
        using var stream = new Java.IO.FileOutputStream(file.FileDescriptor);
        stream.Write(Encoding.UTF8.GetBytes(json));
        file.FileDescriptor!.Sync();
    }

    public IReadOnlyList<string> Names() => [.. Query("%").Select(f => f.Name).Where(f => f.EndsWith(".csv", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal))];

    /// <summary>Asks the file itself, the list does not follow one that grows.</summary>
    public long? Length(string name)
    {
        if (Find(name) is not { } uri) return null;
        using var file = resolver.OpenFileDescriptor(uri, "r");
        return file?.StatSize;
    }

    public Stream Read(string name) => Descriptors.Open(resolver, Find(name) ?? throw new FileNotFoundException(name));

    public TextReader? OpenCsv(string name) => Find(name + ".csv") is { } file ? new StreamReader(resolver.OpenInputStream(file)!) : null;

    public List<SavedRecording> List() =>
        // Up to version 1.6 every recording was called after the Dacia. The date decides the order, not the word before it.
        [.. Named(Recording.NamePrefix, "%.csv").Select(f => new SavedRecording(f.Name[..^4], f.Bytes)).OrderByDescending(r => r.Name[(r.Name.IndexOf('-') + 1)..], StringComparer.Ordinal)];

    /// <summary>Notes written outside a recording; the others travel with theirs.</summary>
    public List<SavedNote> LooseNotes() =>
        [.. Named(OwnerNote.Prefix, "%.json").OrderByDescending(f => f.Name[(f.Name.IndexOf('-') + 1)..], StringComparer.Ordinal).Take(20).Select(f => new SavedNote(f.Name[..^5], TextOf(f.Uri)))];

    string TextOf(Android.Net.Uri file)
    {
        using var reader = new StreamReader(resolver.OpenInputStream(file)!);
        try { return (string?)JsonNode.Parse(reader.ReadToEnd())?["text"] ?? ""; }
        catch (System.Text.Json.JsonException) { return ""; }
    }

    /// <summary>All files of a recording, its notes included, in one archive ready to be sent.</summary>
    public Android.Net.Uri Pack(string name) => Pack(name, Query(name + "%").Select(f => f.Name));

    /// <summary>Everything the application has written since the given moment: drives, notes, values and service books.</summary>
    /// <param name="after">Name of the last recording that was already sent, or null for all.</param>
    public Android.Net.Uri PackAll(string? after)
    {
        foreach (var old in Named("all-drives-", "%.zip")) resolver.Delete(old.Uri, null, null);
        var sent = after is null ? [] : List().SkipWhile(r => r.Name != after).Select(r => r.Name).ToHashSet();
        return Pack($"all-drives-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}", Query("%").Select(f => f.Name)
            .Where(f => (f.EndsWith(".csv", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal)) && f != RecordingService.Current + ".csv" && f != RecordingService.Current + ".json"
                && !sent.Any(s => f.StartsWith(s, StringComparison.Ordinal))));
    }

    Android.Net.Uri Pack(string name, IEnumerable<string> content)
    {
        var target = Find(name + ".zip") ?? Create(name + ".zip", "application/zip");
        // A zip writer seeks, which the shared folder does not allow, so it is built aside.
        var temporary = Path.Combine(context.CacheDir!.AbsolutePath, "share.zip");
        try
        {
            using (var zip = ZipFile.Open(temporary, File.Exists(temporary) ? ZipArchiveMode.Update : ZipArchiveMode.Create))
            {
                foreach (var old in zip.Mode == ZipArchiveMode.Update ? zip.Entries.ToList() : []) old.Delete();
                foreach (var file in content.Where(f => !f.EndsWith(".zip", StringComparison.Ordinal)).ToList())
                {
                    if (Find(file) is not { } source) continue;
                    using var from = resolver.OpenInputStream(source)!;
                    using var to = zip.CreateEntry(file).Open();
                    from.CopyTo(to);
                }
            }
            using var packed = File.OpenRead(temporary);
            using var output = resolver.OpenOutputStream(target, "wt")!;
            packed.CopyTo(output);
        }
        finally { File.Delete(temporary); }
        return target;
    }

    /// <summary>Fills in the weather of recordings that ended without internet.</summary>
    public async Task CompleteWeatherAsync()
    {
        foreach (var file in Query("%.json").OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(50).ToList())
        {
            JsonNode? info;
            using (var reader = new StreamReader(resolver.OpenInputStream(file.Uri)!)) 
                try { info = Former.Json(JsonNode.Parse(await reader.ReadToEndAsync())); }
                catch (System.Text.Json.JsonException) { continue; }
            if (info?["weather"] is not JsonObject waiting || !PhoneWeather.IsWaiting(waiting)) continue;
            if (await PhoneWeather.FetchAsync(waiting, default) is not { } found) return;
            info["weather"] = found;
            WriteInfo(file.Name[..^5], info.ToJsonString(new() { WriteIndented = true }));
        }
    }

    Android.Net.Uri Create(string file, string type)
    {
        var values = new ContentValues();
        values.Put("_display_name", file);
        values.Put("mime_type", type);
        if (ByPath)
        {
            Directory.CreateDirectory(OldFolder);
            values.Put("_data", Path.Combine(OldFolder, file));
        }
        else values.Put("relative_path", Folder);
        return resolver.Insert(Collection, values) ?? throw new IOException(Say.With($"The file {file} cannot be created."));
    }

    Android.Net.Uri? Find(string file) => Query(file).Select(f => f.Uri).FirstOrDefault();

    /// <summary>Files whose name begins this way now or did formerly.</summary>
    IEnumerable<(string Name, long Bytes, Android.Net.Uri Uri)> Named(string start, string rest) => Former.Names(start).Prepend(start).SelectMany(n => Query(n + rest));

    List<(string Name, long Bytes, Android.Net.Uri Uri)> Query(string pattern)
    {
        var found = new List<(string, long, Android.Net.Uri)>();
        using var cursor = ByPath
            ? resolver.Query(Collection, ["_id", "_data"], "_data LIKE ?", [$"{OldFolder}/{pattern}"], null)
            : resolver.Query(Collection, ["_id", "_display_name", "_size"], "relative_path = ? AND _display_name LIKE ?", [Folder, pattern], null);
        while (cursor?.MoveToNext() == true)
        {
            var uri = ContentUris.WithAppendedId(Collection, cursor.GetLong(0));
            if (!ByPath) found.Add((cursor.GetString(1)!, cursor.GetLong(2), uri));
            // The old list neither follows the size of a growing file nor forgets a deleted one.
            else if (new FileInfo(cursor.GetString(1)!) is { Exists: true } file) found.Add((file.Name, file.Length, uri));
        }
        return found;
    }
}

/// <summary>
/// Pushes what was written to the storage every two seconds. The system itself may keep it in memory for half a minute, and a car
/// radio that loses its power with the ignition would lose the end of every drive.
/// </summary>
sealed class Lasting : Stream
{
    readonly Android.OS.ParcelFileDescriptor file;
    readonly Java.IO.FileOutputStream output;
    readonly Timer timer;
    readonly Lock gate = new();
    bool fresh, closed;

    public Lasting(Android.OS.ParcelFileDescriptor file)
    {
        (this.file, output) = (file, new Java.IO.FileOutputStream(file.FileDescriptor));
        // Aside, so that a slow storage does not hold up the reading of the car.
        timer = new Timer(_ => Save(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    void Save()
    {
        lock (gate)
        {
            if (!fresh || closed) return;
            fresh = false;
            try { file.FileDescriptor!.Sync(); } catch (Java.IO.IOException) { }
        }
    }

    public override void Write(byte[] buffer, int offset, int count) { output.Write(buffer, offset, count); fresh = true; }
    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => file.StatSize;
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            Save();
            lock (gate)
                if (!closed) { closed = true; output.Close(); file.Close(); }
        }
        base.Dispose(disposing);
    }
}
