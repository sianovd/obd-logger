using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ObdLogger.Desktop;

namespace ObdLogger.Tests;

/// <summary>Tests that change the language run when no other one does.</summary>
[CollectionDefinition(nameof(Languages), DisableParallelization = true)]
public sealed class Languages
{
    [ModuleInitializer]
    internal static void English() => Say.Use("en");

    public static T In<T>(string language, Func<T> read)
    {
        Say.Use(language);
        try { return read(); } finally { English(); }
    }
}

[Collection(nameof(Languages))]
public partial class LanguageTests
{
    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "src");
    static IEnumerable<string> Files(string pattern) => Directory.GetFiles(Source(), pattern, SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    [GeneratedRegex(@"\{\d+(?::[^{}]*)?\}")] private static partial Regex Hole();
    [GeneratedRegex(@"Say\.It\((?:[^""()]*\? )?""((?:[^""\\]|\\.)*)""(?: : ""((?:[^""\\]|\\.)*)"")?")] private static partial Regex Plain();
    [GeneratedRegex(@"[\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u017F]", RegexOptions.IgnoreCase)] private static partial Regex Accent();
    static string[] Holes(string text) => [.. Hole().Matches(text).Select(m => m.Value).Order()];

    /// <summary>Texts given to Say.With, their values replaced by numbers the way the compiler does it.</summary>
    static IEnumerable<string> Filled(string code)
    {
        const string call = "Say.With($\"";
        for (var at = code.IndexOf(call); at >= 0; at = code.IndexOf(call, at + 1))
        {
            var text = "";
            var count = 0;
            for (var i = at + call.Length; code[i] != '"'; i++)
            {
                if (code[i] == '\\') { text += code[i] == '\\' && code[i + 1] == 'n' ? "\n" : code[i + 1].ToString(); i++; continue; }
                if (code[i] != '{') { text += code[i]; continue; }
                // A value: brackets and texts inside may hold anything, only a colon outside of them begins the format.
                var (depth, quoted, colon, start) = (0, false, -1, i++);
                for (; quoted || depth > 0 || code[i] != '}'; i++)
                    if (code[i] == '\\') i++;
                    else if (code[i] == '"') quoted = !quoted;
                    else if (quoted) continue;
                    else if (code[i] is '(' or '[' or '{') depth++;
                    else if (code[i] is ')' or ']' or '}') depth--;
                    else if (code[i] == ':' && depth == 0 && colon < 0) colon = i;
                text += $"{{{count++}{(colon > start ? code[colon..i].Replace(@"\\", @"\") : "")}}}";
            }
            yield return text;
        }
    }

    [Fact]
    public void Everything_said_has_a_translation_with_the_same_values()
    {
        var said = new HashSet<string>();
        foreach (var file in Files("*.cs"))
        {
            var code = File.ReadAllText(file);
            // Filled in before it is looked up, it would never be found.
            Assert.DoesNotContain("Say.It($", code);
            foreach (Match m in Plain().Matches(code))
                foreach (var g in m.Groups.Values.Skip(1).Where(g => g.Success)) said.Add(g.Value.Replace("\\n", "\n").Replace("\\\"", "\""));
            said.UnionWith(Filled(code));
        }
        foreach (var car in Profiles.Cars)
        {
            said.UnionWith(car.Values.SelectMany(v => new[] { v.Name, v.Group }));
            said.UnionWith(car.Cares.SelectMany(c => new[] { c.Name, c.Area }));
            said.Add(car.Name);
        }
        // Names of cars, units and abbreviations are the same in both languages, and a private profile may add things in the owner's words.
        var missing = said.Where(t => !Say.Known.ContainsKey(t) && t.Any(char.IsLetter) && t is not ("Dacia Logan" or "Lada 2112" or "rpm" or "LPG") && !Accent().IsMatch(t)).ToList();
        Assert.True(missing.Count == 0, string.Join('\n', missing));
        Assert.True(said.Count > 900, $"{said.Count}");
        Assert.All(Say.Known, t => Assert.Equal(Holes(t.Key), Holes(t.Value)));
        Assert.DoesNotContain(Say.Known.Keys, k => Accent().IsMatch(k));
    }

    [Fact]
    public void Czech_is_only_in_its_own_files()
    {
        var czech = Files("*.*").Where(f => Path.GetExtension(f) is ".cs" or ".json" or ".tsv" or ".xml" or ".csproj")
            .Where(f => Path.GetFileName(f) is not ("cs.tsv" or "former-names.tsv") && !f.Contains("values-cs"));
        Assert.DoesNotContain(czech, f => Accent().IsMatch(File.ReadAllText(f)));
    }

    [Theory]
    [InlineData("cs", "cs")]
    [InlineData("sk", "cs")]
    [InlineData("en", "en")]
    [InlineData("de", "en")]
    public void The_device_chooses_the_language(string device, string expected) => Assert.Equal(expected, Languages.In(device, () => Say.Language));

    [Fact]
    public void One_drive_is_told_in_both_languages()
    {
        var d = new DriveSummary();
        d.Value("engine_speed", TimeSpan.FromSeconds(1), 800);
        d.Value("engine_speed", TimeSpan.FromSeconds(61), 0);
        var (english, czech) = (d.Lines(), Languages.In("cs", d.Lines));
        Assert.Equal(english.Count, czech.Count);
        Assert.Contains("Misfires were not read.", english);
        Assert.Contains(Say.Known["Misfires were not read."], czech);
        Assert.DoesNotContain(english, l => Accent().IsMatch(l));
        // A number is written the way of the language.
        Assert.Equal("1.5 V", Say.With($"{1.5:0.0} V"));
        Assert.Equal("1,5 V", Languages.In("cs", () => Say.With($"{1.5:0.0} V")));
    }
}

/// <summary>What the versions with Czech names saved. The old files are made from the table of former names.</summary>
[Collection(nameof(Languages))]
public sealed class FormerTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("obd").FullName;
    public void Dispose() => Directory.Delete(root, true);

    static string Old(string name) => Former.Names(name).FirstOrDefault() ?? name;
    static JsonNode? Old(JsonNode? now) => now switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(Old(p.Key), p.Key is "text" or "name" or "note" or "sentences" ? p.Value?.DeepClone() : Old(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Old)]),
        JsonValue v when v.TryGetValue(out string? word) => Old(word),
        _ => now?.DeepClone(),
    };

    [Fact]
    public async Task A_former_recording_reads_the_same_as_a_present_one()
    {
        var store = new MemoryStore();
        var recording = new Recording(FakeCar.Moving().Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await recording.RunAsync(stop.Token);
        var now = System.Text.Encoding.UTF8.GetString(store.Csv.ToArray());
        var old = string.Join('\n', now.Split('\n').Select(l => l.Split(',') is { Length: > 6 } c && c[5] != "name" ? string.Join(',', [.. c[..5], Old(c[5]), .. c[6..]]) : l));
        Assert.NotEqual(now, old);
        var (a, b) = (History.FromCsv(new StringReader(now)), History.FromCsv(new StringReader(old)));
        Assert.Equal(a.History.Names.Order(), b.History.Names.Order());
        Assert.Equal(a.Summary.Lines(), b.Summary.Lines());
        var info = JsonNode.Parse(store.Json)!;
        Assert.NotEqual(info.ToJsonString(), Old(info)!.ToJsonString());
        Assert.Equal(info.ToJsonString(), Former.Json(Old(info))!.ToJsonString());
        // A folder with both shows and compares both.
        var library = new Library(root);
        var from = Directory.CreateDirectory(Path.Combine(root, "phone")).FullName;
        void Put(string name, string text) => File.WriteAllText(Path.Combine(from, name), text);
        Put("drive-2026-12-27_10-00-00.csv", now);
        Put("drive-2026-12-27_10-00-00.json", store.Json);
        Put(Old("drive-") + "2026-12-26_10-00-00.csv", old);
        Put(Old("drive-") + "2026-12-26_10-00-00.json", Old(info)!.ToJsonString());
        Put(Old("note-") + "2026-12-26_11-00-00.json", """{"text":"own words"}""");
        var taken = library.Import([from]);
        Assert.Equal((2, 1, 0), (taken.Recordings, taken.Notes, taken.Problems.Count));
        Assert.Equal(["own words"], library.Notes(null));
        var facts = library.Recordings().Select(library.Facts).ToList();
        Assert.Equal(2, facts.Count);
        Assert.Equal(["Dacia Logan", "Dacia Logan"], library.Recordings().Select(r => r.Car));
        Assert.Equal(facts[0].Line(), facts[1].Line());
    }

    [Fact]
    public void A_former_library_loses_nothing()
    {
        var car = Cars.Dacia;
        var book = Maintenance.New(car);
        book.Cares[0] = book.Cares[0] with { Km = 1234, Watched = false };
        book.Entries.Add(new("oil", "2026-11-01", 150000, "own words"));
        book.Entries.Add(new(Maintenance.Tyres, "2026-10-01", null, Maintenance.Winter));
        book.SetMileage(new(2026, 12, 20), 158000);
        var values = CarCheck.ToJson(car, new Dictionary<string, Checked> { ["0105"] = new(Ability.Yes, 20, "41053C") }, DateTime.Now);
        // The owner's own words are not translated, only the kinds of tyres are.
        var formerBook = Old(book.ToJson())!;
        foreach (var e in formerBook[Old("entries")]!.AsArray()) if ((string?)e!["text"] == Maintenance.Winter) e["text"] = Say.Known[Maintenance.Winter];
        var files = new Dictionary<string, string>
        {
            [Old("service-book.json")] = formerBook.ToJsonString(),
            [Old("car-values.json")] = Old(values)!.ToJsonString(),
            [Old("settings.json")] = new JsonObject { [Old("car")] = Old("car-lada") }.ToJsonString(),
        };
        Assert.All(files.Keys, f => Assert.NotEqual(f, Former.Of(f)));
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(root, name), text);

        for (var again = 0; again < 2; again++)
        {
            var library = new Library(root);
            Assert.Equal(Cars.Lada, library.Car);
            Assert.Equal(20, library.Results(car)["0105"].Value);
            Assert.Equal(book.ToJson().ToJsonString(), library.Read(car, b => b.ToJson().ToJsonString()));
        }
        Assert.True(File.Exists(Path.Combine(root, "service-book.json")));
        Assert.True(File.Exists(Path.Combine(root, "settings.json")));
        // The former files stay as they were.
        Assert.All(files, f => Assert.Equal(f.Value, File.ReadAllText(Path.Combine(root, f.Key))));
    }

    [Fact]
    public void Former_names_lead_to_present_ones_and_no_further()
    {
        foreach (var signal in Cars.Dacia.Values.Concat(Cars.Lada.Values).Where(v => v.HasNumber || v.IsMain).Select(v => v.RecordedAs)) Assert.Equal(signal, Former.Of(signal));
        foreach (var care in Cars.Dacia.Cares.Concat(Cars.Lada.Cares)) Assert.Equal(care.Id, Former.Of(care.Id));
        Assert.Equal(("drive_drive-2026-12-27_10-00-00", "Dacia Logan"), Former.Setting(Former.Names("drive_").FirstOrDefault() is { } key ? key + "drive-2026-12-27_10-00-00" : "drive_drive-2026-12-27_10-00-00", "Dacia Logan"));
    }
}
