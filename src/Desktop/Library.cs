using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ObdLogger.Desktop;

public sealed record SavedRecording(string Name, long Bytes, string? Car);

/// <summary>What was taken from the files the owner gave, and the service books that wait for a yes.</summary>
public sealed class Imported
{
    public int Recordings, Notes, Values, Known;
    public readonly List<(CarProfile Car, string Json, int Entries)> Books = [];
    public readonly List<string> Problems = [];
}

/// <summary>Everything the application keeps, in one ordinary folder: recordings, service books, values and settings.</summary>
public sealed class Library : IRecordingStore
{
    static readonly System.Text.Json.JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// <summary>The phone's files of this car carry no name of a car.</summary>
    const string First = "car-dacia";
    readonly Lock gate = new();
    readonly JsonObject settings;
    readonly Dictionary<string, Maintenance> books = [];
    readonly Dictionary<string, Dictionary<string, Checked>> results = [];

    public string Folder { get; }
    public string Drives { get; }
    public string Backups => Former.PathOf(Folder, "Backups");

    public Library(string folder)
    {
        Folder = folder;
        Drives = Former.PathOf(folder, "Drives");
        Directory.CreateDirectory(Drives);
        var saved = Former.PathOf(folder, SettingsName);
        settings = File.Exists(saved) ? JsonNode.Parse(File.ReadAllText(saved))!.AsObject() : [];
        if (!File.Exists(saved) || saved == SettingsFile) return;
        // The former file stays where it is.
        settings = new(settings.Select(s => Former.Setting(s.Key, (string?)s.Value)).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value)));
        Write(SettingsFile, settings.ToJsonString(Readable));
    }

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    static string Suffix(CarProfile car) => car.Id == First ? "" : "-" + car.Id;

    /// <summary>A write cut short must not take the old content with it.</summary>
    static void Write(string path, string text)
    {
        File.WriteAllText(path + ".new", text);
        File.Move(path + ".new", path, true);
    }

    // Settings

    const string SettingsName = "settings.json";
    string SettingsFile => Path.Combine(Folder, SettingsName);

    public string? this[string key]
    {
        get { lock (gate) return (string?)settings[key]; }
        set
        {
            lock (gate)
            {
                if (value is null) settings.Remove(key); else settings[key] = value;
                Write(SettingsFile, settings.ToJsonString(Readable));
            }
        }
    }

    // Cars

    public CarProfile Car => Profiles.Find(this["car"]) ?? Profiles.Find(First)!;

    /// <summary>Chosen by hand: the next control unit that talks this car's way is taken for it.</summary>
    public void Choose(CarProfile car) { this["car"] = car.Id; this["print_" + car.Id] = null; }

    public void Met(CarProfile car, string print)
    {
        // A strange car does not become the one that is expected tomorrow.
        if (car.Foreign) return;
        this["car"] = car.Id;
        this["print_" + car.Id] = print;
    }

    public Garage Garage() => new(Profiles.Cars, Car,
        Profiles.Cars.Select(c => (c.Id, Print: this["print_" + c.Id])).Where(p => p.Print is not null).ToDictionary(p => p.Id, p => p.Print!), ChoiceFor)
    {
        KnownTroubles = car => this["troubles_" + car.Id]?.Split(' ', StringSplitOptions.RemoveEmptyEntries),
        Vacuum = car => new(IdleVacuum.Read(this["vacuum_petrol_" + car.Id]), IdleVacuum.Read(this["vacuum_lpg_" + car.Id])),
    };

    public void RememberTroubles(CarProfile car, IEnumerable<string> troubles) => this["troubles_" + car.Id] = string.Join(' ', troubles);

    public void RememberVacuum(CarProfile car, DriveSummary drive)
    {
        foreach (var (fuel, now) in new[] { ("petrol_", drive.Vacuum.Petrol), ("lpg_", drive.Vacuum.Gas) })
            if (now is { } value) this["vacuum_" + fuel + car.Id] = IdleVacuum.Write(IdleVacuum.Read(this["vacuum_" + fuel + car.Id]), value);
    }

    readonly Dictionary<string, (long Bytes, DateTime Info, DriveFacts Facts)> facts = [];

    /// <summary>The drive in a few numbers. Reading a long one takes a while, so it is done once for each file.</summary>
    public DriveFacts Facts(SavedRecording r)
    {
        var told = File.GetLastWriteTimeUtc(Drive(r.Name + ".json"));
        lock (facts) if (facts.TryGetValue(r.Name, out var known) && known.Bytes == r.Bytes && known.Info == told) return known.Facts;
        using var file = new StreamReader(PathOf(r.Name));
        var fresh = DriveFacts.From(r.Name, TimeOf(r.Name), r.Car, History.FromCsv(file).Summary, Info(r.Name));
        lock (facts) facts[r.Name] = (r.Bytes, told, fresh);
        return fresh;
    }

    // Values

    static string ValuesName(CarProfile car) => $"car-values{Suffix(car)}.json";

    public IReadOnlyDictionary<string, Checked> Results(CarProfile car)
    {
        lock (gate)
        {
            if (results.TryGetValue(car.Id, out var known)) return known;
            var file = Former.PathOf(Folder, ValuesName(car));
            try { return results[car.Id] = File.Exists(file) ? CarCheck.FromJson(File.ReadAllText(file)) : []; }
            catch (System.Text.Json.JsonException) { return results[car.Id] = []; }
        }
    }

    /// <summary>An interrupted check keeps what was known before about the values it did not reach.</summary>
    public void SaveResults(CarProfile car, IReadOnlyDictionary<string, Checked> found)
    {
        lock (gate)
        {
            var all = new Dictionary<string, Checked>(Results(car));
            foreach (var (id, value) in found) all[id] = value;
            Write(Path.Combine(Folder, ValuesName(car)), CarCheck.ToJson(car, all, DateTime.Now).ToJsonString(Readable));
            results[car.Id] = all;
        }
    }

    string Decision(CarProfile car, string id) => $"read{Suffix(car)}_{id}";
    public Dictionary<string, bool> Decisions(CarProfile car) =>
        car.Values.Select(v => (v.Id, Read: this[Decision(car, v.Id)])).Where(d => d.Read is not null).ToDictionary(d => d.Id, d => d.Read == "yes");
    public void Decide(CarProfile car, string id, bool read) => this[Decision(car, id)] = read ? "yes" : "no";

    Choice ChoiceFor(CarProfile car)
    {
        var known = Results(car);
        return Choice.From(car, Decisions(car), id => known.GetValueOrDefault(id)?.Ability is { } a ? a is Ability.Yes or Ability.RawOnly : null);
    }

    // Service books

    static string BookName(CarProfile car) => $"service-book{Suffix(car)}.json";
    public string BookFile(CarProfile car) => Former.PathOf(Folder, BookName(car));
    void Save(CarProfile car, Maintenance book) => Write(Path.Combine(Folder, BookName(car)), book.ToJson().ToJsonString(Readable));

    public T Read<T>(CarProfile car, Func<Maintenance, T> read) { lock (gate) return read(Book(car)); }

    public void Change(CarProfile car, Action<Maintenance> change)
    {
        lock (gate)
        {
            var book = Book(car);
            change(book);
            Save(car, book);
        }
    }

    // A book that cannot be read is not replaced by an empty one: the error is shown and the file stays.
    Maintenance Book(CarProfile car)
    {
        if (books.TryGetValue(car.Id, out var known)) return known;
        var file = BookFile(car);
        var book = File.Exists(file) ? Maintenance.FromJson(car, File.ReadAllText(file)) : Maintenance.New(car);
        // One found under its former name is written under the present one; the former file stays where it is.
        if (File.Exists(file) && Path.GetFileName(file) != BookName(car)) Save(car, book);
        return books[car.Id] = book;
    }

    /// <summary>The book from the phone takes the place of the one here, which is put aside.</summary>
    public void ReplaceBook(CarProfile car, string json)
    {
        lock (gate)
        {
            var book = Maintenance.FromJson(car, json);
            if (File.Exists(BookFile(car)))
            {
                Directory.CreateDirectory(Backups);
                File.Copy(BookFile(car), Path.Combine(Backups, $"service-book{Suffix(car)}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.json"));
            }
            Save(car, book);
            books[car.Id] = book;
        }
    }

    // Recordings

    string Drive(string file) => Path.Combine(Drives, file);
    public Stream CreateCsv(string name) => new FileStream(Drive(name + ".csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    public void WriteInfo(string name, string json) => Write(Drive(name + ".json"), json);
    public string PathOf(string name) => Drive(name + ".csv");

    public List<SavedRecording> Recordings() =>
        // Up to version 1.6 every recording was called after the Dacia. The date decides the order, not the word before it.
        [.. new DirectoryInfo(Drives).GetFiles("*.csv").Where(f => DriveName.Match(f.Name) is { Success: true } m && m.Length == f.Name.Length - 4)
            .Select(f => f.Name[..^4]).Select(n => new SavedRecording(n, new FileInfo(PathOf(n)).Length, CarOf(n)))
            .OrderByDescending(r => TimePart(r.Name), StringComparer.Ordinal)];

    static string TimePart(string name) => name[(name.IndexOf('-') + 1)..];
    public static DateTime? TimeOf(string name) =>
        DateTime.TryParseExact(TimePart(name), "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    public void RememberDrive(string recording, string car) => this["drive_" + recording] = car;
    string? CarOf(string recording) => this["drive_" + recording] ?? (recording.StartsWith("dacia-") ? "Dacia Logan" : null);

    public JsonNode? Info(string name)
    {
        try { return File.Exists(Drive(name + ".json")) ? Former.Json(JsonNode.Parse(File.ReadAllText(Drive(name + ".json")))) : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Notes of one recording, or those written outside of any.</summary>
    public List<string> Notes(string? recording) =>
        [.. Former.Names(OwnerNote.Prefix).Prepend(OwnerNote.Prefix).SelectMany(p => Directory.GetFiles(Drives, $"{(recording is null ? "" : recording + "-")}{p}*.json")).OrderBy(f => f[^24..], StringComparer.Ordinal)
            .Select(f => (string?)Info(Path.GetFileNameWithoutExtension(f))?["text"]).OfType<string>().Where(t => t != "")];

    // Import

    const string Time = @"\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d";
    static readonly Regex DriveName = new(Former.AnyOf(Recording.NamePrefix) + Time), NoteName = new($"(?:{Former.AnyOf(Recording.NamePrefix)}{Time}-)?{Former.AnyOf(OwnerNote.Prefix)}{Time}"),
        ValuesOf = new(Former.AnyOf("car-values")), BookOf = new(Former.AnyOf("service-book"));

    /// <summary>Takes archives, single files and folders as they came from a phone, a car radio or a flash drive.
    /// Names may have something added on the way, so only the known part of them counts.</summary>
    public Imported Import(IEnumerable<string> paths)
    {
        var done = new Imported();
        // Of what was saved under a former and a present name the present one is newer, so it comes last.
        static bool IsPresent(string file) => file.Contains("car-values") || file.Contains("service-book");
        foreach (var path in paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p) : [p]).OrderBy(p => IsPresent(Path.GetFileName(p))))
            try
            {
                if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var zip = ZipFile.OpenRead(path);
                    foreach (var entry in zip.Entries.Where(e => e.Name != "").OrderBy(e => IsPresent(e.Name))) Take(entry.Name, entry.Open, done);
                }
                else Take(Path.GetFileName(path), () => File.OpenRead(path), done);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { done.Problems.Add($"{Path.GetFileName(path)}: {e.Message}"); }
        return done;
    }

    /// <summary>Folders the phone or car radio filled on drives that are plugged in now.</summary>
    public static IEnumerable<string> OnFlashDrives()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable))
            foreach (var place in (string[])["Dacia", @"Android\data\cz.osobni.daciaobd\files\Dacia"])
            {
                var folder = Path.Combine(drive.Name, place);
                // An empty card reader is a drive too, only not a ready one.
                if (Directory.Exists(folder)) yield return folder;
            }
    }

    void Take(string file, Func<Stream> open, Imported done)
    {
        var csv = file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        if (!csv && !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (csv)
            {
                if (DriveName.Match(file) is not { Success: true } drive) return;
                using (var reader = new StreamReader(open()))
                    if (reader.ReadLine() != CsvLog.Header) { done.Problems.Add(Say.With($"{file}: this is not a recording of the application.")); return; }
                if (Keep(drive.Value + ".csv", open)) done.Recordings++; else done.Known++;
                return;
            }
            var note = NoteName.Match(file);
            var side = DriveName.Match(file);
            var values = ValuesOf.IsMatch(file);
            var book = !values && BookOf.IsMatch(file);
            if (!note.Success && !side.Success && !values && !book) return;
            string text;
            using (var reader = new StreamReader(open())) text = reader.ReadToEnd();
            if (Former.Json(JsonNode.Parse(text)) is not JsonObject json) throw new InvalidDataException(Say.It("the content is not from the application."));
            if (note.Success) { if (Keep(note.Value + ".json", open)) done.Notes++; else done.Known++; }
            else if (side.Success)
            {
                Keep(side.Value + ".json", open);
                if ((string?)json["car"] is { } name) RememberDrive(side.Value, name);
            }
            else
            {
                var car = Profiles.Cars.FirstOrDefault(c => !c.Foreign && c.Name == (string?)json["car"]) ?? throw new InvalidDataException(Say.With($"the car {(string?)json["car"]} is not known."));
                if (values) { SaveResults(car, CarCheck.FromJson(text)); done.Values++; }
                else done.Books.Add((car, text, Maintenance.FromJson(car, text).Entries.Count));
            }
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or InvalidOperationException or FormatException or NullReferenceException)
        {
            done.Problems.Add($"{file}: {(e is InvalidDataException ? e.Message : Say.It("the file is damaged or not from the application."))}");
        }
    }

    /// <summary>False when the same file is already here. Of two versions the longer one is the finished one.</summary>
    bool Keep(string name, Func<Stream> open)
    {
        var (target, fresh) = (Drive(name), Drive(name) + ".new");
        using (var from = open())
        using (var to = File.Create(fresh)) from.CopyTo(to);
        if (File.Exists(target) && new FileInfo(target).Length >= new FileInfo(fresh).Length) { File.Delete(fresh); return false; }
        File.Move(fresh, target, true);
        return true;
    }
}
