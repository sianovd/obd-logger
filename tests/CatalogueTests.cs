using System.Text.Json.Nodes;

namespace ObdLogger.Tests;

public class CatalogueTests
{
    static double? D(string id, params byte[] data) => Cars.Dacia.Find(id)!.Decode(data);

    [Fact]
    public void Numbers_come_out_of_the_bytes_as_the_definition_says()
    {
        Assert.Equal(12.34, D("222005", 0x04, 0xD2)!.Value, 6);
        Assert.Equal(1, D("2228AE", 0x01));
        Assert.Equal(0, D("2228AE", 0xFE));
        Assert.Equal(4 * 0x10203, D("222854", 0x01, 0x02, 0x03));
        Assert.Equal(20, D("222007", 0x0B, 0x72)!.Value, 6);
        Assert.Null(D("222005", 0x04));
        Assert.Equal("LPG", Cars.Dacia.Find("2228AE")!.Show(1));
        Assert.Equal("12.34 V", Cars.Dacia.Find("222005")!.Show(12.34));
    }

    [Fact]
    public void Common_values_agree_with_the_ones_the_main_loop_decodes()
    {
        foreach (var s in Cars.Dacia.Standard)
        {
            byte[] data = [.. new byte[] { 0x65, 0x42 }.Take(s.Length)];
            Assert.Equal(s.Decode(data), Cars.Dacia.Find("01" + s.Id)!.Decode(data)!.Value, 3);
        }
    }

    [Fact]
    public void Every_name_in_a_recording_belongs_to_one_value()
    {
        var names = Cars.Dacia.Values.Where(v => !v.IsMain && v.HasNumber).Select(v => v.RecordedAs)
            .Concat(Cars.Dacia.Standard.Concat(Cars.Dacia.Makers).Select(s => s.Name)).ToList();
        Assert.Empty(names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(names, n => Assert.Matches("^[a-z0-9_]+$", n));
    }

    [Fact]
    public void Immobilizer_and_numbers_of_the_car_are_never_read()
    {
        foreach (var id in new[] { "222248", "222249", "22224A", "22224B", "22224C", "22F190", "22F802", "22F187" })
        {
            Assert.True(Cars.Dacia.Find(id)!.Private);
            Assert.False(CommandGuard.IsAllowed(id));
        }
    }

    [Fact]
    public void Decisions_change_what_is_recorded_but_engine_speed_stays()
    {
        var c = Choice.From(Cars.Dacia, new Dictionary<string, bool> { ["010C"] = false, ["010B"] = false, ["222422"] = true, ["222005"] = false }, id => id == "222007" ? false : null);
        Assert.Equal(["010B"], c.Skipped);
        Assert.Contains(c.Extra, v => v.Id == "222422");
        Assert.DoesNotContain(c.Extra, v => v.Id is "222005" or "222007");
        // Everything else the car may give is read too, only seldom.
        Assert.Contains(c.Rare, v => v.Id == "222001");
        Assert.DoesNotContain(c.Rare, v => c.Extra.Contains(v) || !v.Safe);
    }

    [Fact]
    public async Task The_check_tries_each_safe_value_once_and_survives_a_break()
    {
        var car = new FakeCar { EngineRuns = false };
        var broken = false;
        car.Live = c =>
        {
            if (c != "222005") return null;
            if (!broken) { broken = true; return [0x01]; }
            return [0x04, 0xD2];
        };
        var check = new CarCheck(car.Connect, Garage.Of(Cars.Dacia));
        var steps = new List<CheckProgress>();
        check.Changed += steps.Add;
        await check.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(Cars.Dacia.Values.Count(v => v.Safe), check.Results.Count);
        Assert.Equal(Ability.RawOnly, check.Results["222005"].Ability);
        Assert.Equal(Ability.Yes, check.Results["222841"].Ability);
        Assert.Equal(Ability.No, check.Results["222007"].Ability);
        Assert.Equal(Ability.No, check.Results["012C"].Ability);
        Assert.Equal(28, check.Results["0105"].Value);
        Assert.True(steps[^1].Finished);
        Assert.All(car.Received, c => Assert.True(CommandGuard.IsAllowed(c), c));
        var back = CarCheck.FromJson(CarCheck.ToJson(Cars.Dacia, check.Results, DateTime.Now).ToJsonString());
        Assert.Equal(check.Results.Count, back.Count);
        Assert.Equal(check.Results["0105"], back["0105"]);
    }
}

public class SummaryTests
{
    static TimeSpan T(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void A_misfire_is_told_with_its_cylinder_and_what_the_engine_did()
    {
        var d = new DriveSummary();
        void At(double s, double kpa, double count)
        {
            d.Value("engine_speed", T(s), 2500); d.Value("speed", T(s), 60); d.Value("intake_pressure", T(s), kpa); d.Value("misfires_cylinder_3", T(s), count);
        }
        At(1, 80, 7); At(2, 80, 7); At(3, 30, 8);           // throttle closed
        for (var s = 4; s < 12; s++) At(s, 85, 8);
        At(12, 86, 10);                                     // under load
        At(13, 86, 0); At(14, 86, 0);                       // the unit began again from zero
        d.Mark(T(12.5)); d.Mark(T(60));
        Assert.Equal([Situation.ThrottleReleased, Situation.UnderLoad], d.Misfires.Select(m => m.Situation));
        Assert.Equal(3, d.Total);
        var text = string.Join('\n', d.Lines());
        Assert.Contains("The engine misfired 3×: cylinder 3: 3×.", text);
        Assert.Contains("Notes: 2. At the same moment the engine misfired: 1×.", text);
    }

    [Fact]
    public void Nothing_read_is_not_reported_as_nothing_wrong()
    {
        var d = new DriveSummary();
        Assert.Equal(["The engine did not run during the recording."], d.Lines());
        d.Value("engine_speed", T(1), 800);
        Assert.Contains("Misfires were not read.", d.Lines());
        Assert.DoesNotContain(d.Lines(), l => l.Contains("misfire once"));
    }

    [Fact]
    public void Charge_follows_the_battery_table()
    {
        Assert.Equal(100, BatteryWatch.ChargeOf(12.95));
        Assert.Equal(75, BatteryWatch.ChargeOf(12.575));
        Assert.Null(BatteryWatch.ChargeOf(12.0));
    }

    [Fact]
    public void A_chart_keeps_the_shortest_peak()
    {
        var h = new History();
        for (var i = 0; i < 10000; i++) h.Add("x", i / 10.0, i == 5003 ? 99 : i % 7);
        var points = h.Window("x", 100, 900, 200);
        Assert.InRange(points.Count, 200, 402);
        Assert.Contains(points, p => p.Value == 99);
        Assert.Equal(points.OrderBy(p => p.At), points);
        Assert.Equal(99, h.At("x", 500.35f));
        Assert.Null(h.At("x", 2000));
    }
}

public class NewRecordingTests : RecordingTest
{
    static async Task<(MemoryStore Store, Recording Recording, FakeCar Car, Progress Last)> Run(FakeCar car, double seconds, Choice? choice = null, Action<Recording>? during = null, Func<Place?>? place = null)
    {
        var store = new MemoryStore();
        var recording = new Recording(car.Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia, choice), place: place);
        Progress last = null!;
        recording.Changed += p => last = p;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var run = recording.RunAsync(stop.Token);
        during?.Invoke(recording);
        await run.WaitAsync(TimeSpan.FromSeconds(seconds + 25));
        Assert.All(car.Received, c => Assert.True(CommandGuard.IsAllowed(c), c));
        return (store, recording, car, last);
    }

    [Fact]
    public async Task The_quick_way_of_asking_is_used_where_the_adapter_knows_it()
    {
        var (store, _, car, _) = await Run(new FakeCar(), 6);
        var speed = JsonNode.Parse(store.Json)!["request_time_ms"]!;
        Assert.True((double)speed["with_reply_count"]! < (double)speed["plain"]!);
        Assert.Contains(car.Received.TakeLast(100), c => c.StartsWith("01") && c.Length % 2 == 1);
    }

    [Fact]
    public async Task An_adapter_without_it_is_read_the_usual_way()
    {
        var (store, _, car, _) = await Run(new FakeCar { KnowsCount = false }, 5);
        Assert.Null(JsonNode.Parse(store.Json)!["request_time_ms"]!["with_reply_count"]);
        Assert.Equal(2, car.Received.Count(c => c.Length % 2 == 1 && !c.StartsWith("AT")));
        Assert.Contains(Of(store, "engine_speed"), r => r[8] == "ok");
    }

    [Fact]
    public async Task Chosen_values_are_added_and_skipped_ones_left_out()
    {
        var choice = Choice.From(Cars.Dacia, new Dictionary<string, bool> { ["010B"] = false, ["222841"] = false }, id => id.StartsWith("222847") || Cars.Dacia.Find(id)!.IsMain);
        var (store, _, _, _) = await Run(new FakeCar(), 6, choice);
        Assert.Contains(Of(store, "knocking_cylinder_1"), r => r[8] == "ok");
        Assert.Empty(Of(store, "intake_pressure"));
        Assert.Empty(Of(store, "misfires_cylinder_1"));
        Assert.True(Of(store, "knocking_cylinder_1").Count < Of(store, "engine_speed").Count);
    }

    [Fact]
    public async Task Each_kilometre_is_written_down_with_its_time_and_place()
    {
        var asked = 0;
        var car = new FakeCar { Live = c => c == "222006" ? [2, 0x69, (byte)(0x10 + asked++)] : null };
        var choice = Choice.From(Cars.Dacia, new Dictionary<string, bool>(), id => id == RouteLog.Odometer);
        var (store, _, _, last) = await Run(car, 14, choice, place: () => new(49.8, 15.4, 5, DateTimeOffset.Now));
        var info = JsonNode.Parse(store.Json)!;
        var rows = info["kilometres"]!.AsArray();
        Assert.True(rows.Count >= 3, rows.ToJsonString());
        var km = rows.Select(r => (double)r!["total_km"]!).ToList();
        Assert.InRange(km[0], 157968, 157969); // the car moves on with every question, the probe included
        Assert.All(km.Zip(km.Skip(1)), p => Assert.True(p.Second >= p.First));
        Assert.True(km[^1] > km[0]);
        Assert.Equal(49.8, (double)rows[1]!["latitude"]!);
        Assert.Equal(km[0], (double)info["state_at_start"]!["total_km"]!);
        Assert.Contains("Mileage: 157", string.Join(' ', last.Summary!));
    }

    [Fact]
    public void Without_the_mileage_the_kilometres_come_from_the_speed()
    {
        var route = new RouteLog(() => null);
        var added = Enumerable.Range(0, 121).Count(s => route.Speed(TimeSpan.FromSeconds(s), 90));
        Assert.InRange(added, 3, 4); // the start, kilometres 1 and 2, and 3 just at the end
        var rows = route.ToJson();
        Assert.Null(rows[1]!["total_km"]);
        Assert.InRange((double)rows[1]!["driven_km"]!, 1, 1.03);
        // A gap adds nothing.
        route.Speed(TimeSpan.FromSeconds(1000), 90);
        route.Finish(TimeSpan.FromSeconds(1000));
        Assert.InRange((double)route.ToJson()[^1]!["driven_km"]!, 2.9, 3.1);
        Assert.Null(route.Range());
    }

    [Fact]
    public async Task A_note_marks_the_moment_typing_began_and_the_summary_is_saved()
    {
        var (store, recording, _, last) = await Run(new FakeCar(), 6, during: r => _ = Task.Delay(4000).ContinueWith(_ => r.Mark(DateTimeOffset.Now.AddSeconds(-1))));
        Assert.InRange(double.Parse(Assert.Single(Of(store, "note"))[2]), 2800, 3800);
        Assert.Contains("Notes: 1.", string.Join(' ', last.Summary!));
        Assert.Equal(1, last.Marks);
        Assert.Single(JsonNode.Parse(store.Json)!["summary"]!["marks_s"]!.AsArray());
        Assert.Single(recording.History.Events(0, 100).Marks);
        store.Csv.ToArray();
        var again = History.FromCsv(new StreamReader(new MemoryStream(store.Csv.ToArray())));
        Assert.Single(again.Summary.Marks);
        Assert.NotEmpty(again.History.Window("engine_speed", 0, 100, 50));
    }

    [Fact]
    public async Task Steps_of_connecting_and_the_resting_battery_are_kept()
    {
        var car = new FakeCar { IgnitionOn = false, Volts = 12.6 };
        _ = Task.Delay(2500).ContinueWith(_ => car.IgnitionOn = true);
        var (store, _, _, _) = await Run(car, 7);
        var info = JsonNode.Parse(store.Json)!;
        Assert.Equal(12.6, (double)info["battery"]!["resting_ignition_off_V"]!);
        Assert.Equal(["Connecting", "Preparing", "WaitingForCar", "Checking", "Recording"],
            info["connecting"]!.AsArray().Select(p => (string)p!["step"]!).Take(5));
    }

    [SkippableDrive]
    public void The_real_drive_gives_the_known_result()
    {
        using var file = new StreamReader(Environment.GetEnvironmentVariable("DACIA_DRIVE")!);
        var (history, summary) = History.FromCsv(file);
        Console.WriteLine(string.Join('\n', summary.Lines()));
        File.WriteAllText(Environment.GetEnvironmentVariable("DACIA_DRIVE") + ".txt", string.Join('\n', summary.Lines()) + $"\n{history.End}\n" + string.Join('\n', summary.Misfires));
        Assert.Equal(20, summary.Total);
    }
}

/// <summary>Runs only where the path of a real recording is given; recordings are not part of the project.</summary>
sealed class SkippableDriveAttribute : FactAttribute
{
    public SkippableDriveAttribute() { if (Environment.GetEnvironmentVariable("DACIA_DRIVE") is null) Skip = "DACIA_DRIVE is not set."; }
}
