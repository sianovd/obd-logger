using System.IO.Compression;
using ObdLogger.Desktop;

namespace ObdLogger.Tests;

/// <summary>What the Windows application keeps and takes over from the phone.</summary>
public sealed class LibraryTests : IDisposable
{
    const string Drive = "drive-2026-12-27_10-00-00";
    readonly string root = Directory.CreateTempSubdirectory("cars").FullName;
    string Inbox => Directory.CreateDirectory(Path.Combine(root, "in")).FullName;
    Library New() => new(Path.Combine(root, "home"));
    public void Dispose() => Directory.Delete(root, true);

    string Put(string file, string text)
    {
        File.WriteAllText(Path.Combine(Inbox, file), text);
        return Path.Combine(Inbox, file);
    }

    static string Csv(int rows = 1) => CsvLog.Header + "\n" + string.Concat(Enumerable.Range(0, rows).Select(i => $"s,2026,{i * 1000},1,0C,engine_speed,{900 + i},rpm,ok,41\n"));

    [Fact]
    public void An_archive_from_the_phone_is_taken_once_and_knows_its_car()
    {
        var zip = Path.Combine(Inbox, "abc123-" + Drive + ".zip");
        using (var to = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var (name, text) in new[] { (Drive + ".csv", Csv()), (Drive + ".json", """{"car":"Lada 2112"}"""), (Drive + "-note-2026-12-27_10-05-00.json", """{"text":"It jerked"}""") })
                using (var entry = new StreamWriter(to.CreateEntry(name).Open())) entry.Write(text);
        var library = New();
        var done = library.Import([zip]);
        Assert.Equal((1, 1, 0), (done.Recordings, done.Notes, done.Problems.Count));
        var saved = Assert.Single(library.Recordings());
        Assert.Equal((Drive, "Lada 2112"), (saved.Name, saved.Car));
        Assert.Equal(["It jerked"], library.Notes(Drive));
        Assert.Empty(library.Notes(null));
        Assert.Equal((0, 0, 2), library.Import([zip]) is var again ? (again.Recordings, again.Notes, again.Known) : default);
    }

    [Fact]
    public void The_longer_version_of_a_recording_wins()
    {
        var library = New();
        library.Import([Put(Drive + ".csv", Csv(5))]);
        library.Import([Put(Drive + " (1).csv", Csv(2))]);
        Assert.Equal(Csv(5), File.ReadAllText(library.PathOf(Drive)));
        library.Import([Put(Drive + " (2).csv", Csv(9))]);
        Assert.Equal(Csv(9), File.ReadAllText(library.PathOf(Drive)));
    }

    [Fact]
    public void A_folder_is_searched_and_strange_files_change_nothing()
    {
        Put("photo.jpg", "x"); Put("something.json", "{}"); Put("table.csv", "a,b");
        Put(Drive + ".csv", "a,b\n1,2");
        Put("service-book-1.json", "[1]"); Put("service-book-2.json", """{"car":"Trabant"}"""); Put("service-book-3.json", "{"); Put("service-book-4.json", """{"car":"Dacia Logan"}""");
        Put("bad.zip", "this is no zip");
        var library = New();
        var done = library.Import([Inbox]);
        Assert.Equal((0, 0, 0, 0), (done.Recordings, done.Notes, done.Values, done.Books.Count));
        Assert.Equal(6, done.Problems.Count);
        Assert.Empty(library.Recordings());
        Assert.Empty(Directory.GetFiles(library.Drives));
    }

    [Fact]
    public void A_name_from_an_archive_never_leaves_the_folder()
    {
        var zip = Path.Combine(Inbox, "x.zip");
        using (var to = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var entry = new StreamWriter(to.CreateEntry($"../../{Drive}.csv").Open())) entry.Write(Csv());
        var library = New();
        library.Import([zip]);
        Assert.Single(library.Recordings());
        Assert.Empty(Directory.GetFiles(root, "*.csv"));
    }

    [Fact]
    public void A_service_book_from_the_phone_replaces_this_one_and_keeps_a_copy()
    {
        var library = New();
        var car = Cars.Dacia;
        library.Change(car, b => b.Entries.Add(new("", "2026-12-01", null, "Written on the computer")));
        var phone = Maintenance.New(car);
        phone.Entries.Add(new("", "2026-12-20", 1000, "Written on the phone"));
        var (found, json, entries) = Assert.Single(library.Import([Put("55-service-book-2026-12-27_16-33-34.json", phone.ToJson().ToJsonString())]).Books);
        Assert.Equal((car.Id, phone.Entries.Count), (found.Id, entries));
        // Reading the file alone changes nothing.
        Assert.Contains(library.Read(car, b => b.Entries.ToList()), e => e.Text == "Written on the computer");
        library.ReplaceBook(found, json);
        var texts = New().Read(car, b => b.Entries.Select(e => e.Text).ToList());
        Assert.Contains("Written on the phone", texts);
        Assert.DoesNotContain("Written on the computer", texts);
        Assert.Contains("Written on the computer", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(library.Folder, "Backups")))));
    }

    [Fact]
    public void Values_choices_and_the_met_car_survive_a_restart()
    {
        var library = New();
        var lada = Profiles.Find("car-lada")!;
        library.Import([Put("car-values-car-lada.json", CarCheck.ToJson(lada, new Dictionary<string, Checked> { ["0105"] = new(Ability.Yes, 20, "41053C") }, DateTime.Now).ToJsonString())]);
        library.Decide(lada, "0105", false);
        library.Met(lada, "print");
        library.Met(Profiles.Unknown, "strange");
        var next = New();
        Assert.Equal(lada, next.Car);
        Assert.Equal("print", next.Garage().Prints[lada.Id]);
        Assert.Equal(20, next.Results(lada)["0105"].Value);
        Assert.False(next.Decisions(lada)["0105"]);
        Assert.Empty(next.Results(Cars.Dacia));
    }

    [Fact]
    public async Task A_drive_is_recorded_into_the_folder_and_read_back()
    {
        var library = New();
        var recording = new Recording(FakeCar.Moving().Connect, library, () => "test", _ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()), Garage.Of(Cars.Dacia));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await recording.RunAsync(stop.Token);
        var saved = Assert.Single(library.Recordings());
        using var file = new StreamReader(library.PathOf(saved.Name));
        Assert.Contains("engine_speed", History.FromCsv(file).History.Names);
        Assert.Equal("Dacia Logan", (string?)library.Info(saved.Name)!["car"]);
    }

    [Fact]
    public void Many_drives_are_put_side_by_side()
    {
        var library = New();
        string Rows(int volts) => CsvLog.Header + "\n" + string.Concat(Enumerable.Range(0, 200).Select(i => $"s,2026,{i * 1000},1,0C,engine_speed,1500,rpm,ok,41\ns,2026,{i * 1000},1,ATRV,adapter_voltage,{volts},V,ok,x\n"));
        string Side(string codes) => $$"""{"car":"Dacia Logan","state_at_start":{"codes_stored":{"codes":[{{codes}}]},"mode_06":[{"monitor":"21","test":"0A","value":17,"maximum":6}]},"clock_behind_s":3600}""";
        library.Import([Put("drive-2026-12-27_10-00-00.csv", Rows(14)), Put("drive-2026-12-27_10-00-00.json", Side("\"P0420\"")),
            Put("drive-2026-12-28_10-00-00.csv", Rows(12)), Put("drive-2026-12-28_10-00-00.json", Side("\"P0420\",\"P0301\""))]);
        var facts = library.Recordings().Select(library.Facts).ToList();
        Assert.Equal(new DateTime(2026, 12, 28, 11, 0, 0), facts[0].At);
        Assert.Contains("catalyst test 17", facts[0].Line());
        var lines = DriveOverview.Lines(facts);
        Assert.StartsWith("⚠ The battery is not charging: in 1 of 2 drives, last on 28 Dec 2026", lines[0]);
        Assert.Contains("Newly stored faults on 28 Dec 2026: P0301.", lines);
        // What was read once is not read again until the file changes.
        Assert.Same(facts[0], library.Facts(library.Recordings()[0]));
    }
}
