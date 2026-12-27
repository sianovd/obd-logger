using System.Text.Json.Nodes;
using static ObdLogger.Tests.FakeCar;

namespace ObdLogger.Tests;

/// <summary>Real-time tests; each class runs in parallel with the others.</summary>
public abstract class RecordingTest
{
    private protected static async Task<MemoryStore> Run(FakeCar car, double seconds, Action<Progress>? watch = null,
        Func<CancellationToken, Task<JsonObject>>? weather = null)
    {
        var store = new MemoryStore();
        var recording = new Recording(car.Connect, store, () => "test", weather ?? (_ => Task.FromResult(new JsonObject { ["temperature_C"] = 3 })), Garage.Of(Cars.Dacia));
        if (watch is not null) recording.Changed += watch;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        await recording.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(seconds + 25));
        Assert.All(car.Received, c => Assert.True(CommandGuard.IsAllowed(c), c));
        Assert.All(store.Rows, r => Assert.Equal(10, r.Length));
        return store;
    }

    private protected static List<string[]> Of(MemoryStore s, string name) => s.Rows.Where(r => r[5] == name).ToList();

    private protected static async Task BadReply(Trouble trouble, string status)
    {
        var store = await Run(new FakeCar { OnFast = n => n == 40 ? trouble : Trouble.None }, 5);
        var bad = Of(store, "engine_speed").Where(r => r[8] != "ok").ToList();
        Assert.Equal(status, Assert.Single(bad)[8]);
        Assert.Equal("", bad[0][6]);
        Assert.Equal("ok", Of(store, "engine_speed")[^1][8]);
    }
}

public class WholeRecordingTests : RecordingTest
{
    [Fact]
    public async Task Everything_lands_in_one_file_and_values_of_one_request_share_its_number()
    {
        var states = new List<RecordingState>();
        var store = await Run(new FakeCar(), 4, p => { lock (states) states.Add(p.State); });
        foreach (var s in Cars.Dacia.Standard.Concat(Cars.Dacia.Makers)) Assert.Contains(Of(store, s.Name), r => r[8] == "ok");
        Assert.True(Of(store, "engine_speed").Count / 4.0 >= 5, "fast values too slow");
        Assert.Equal(6, store.Rows.GroupBy(r => r[3]).Max(g => g.Count()));
        Assert.Equal("258", Of(store, "misfires_cylinder_3")[0][6]);
        var info = JsonNode.Parse(store.Json)!;
        Assert.Equal("P0420", (string)info["state_at_start"]!["codes_stored"]!["codes"]![0]!);
        Assert.Equal("P1300", (string)info["state_at_end"]!["freeze_frame"]!["02"]!["code"]!);
        Assert.Equal(42, (int)info["state_at_end"]!["mode_06"]![0]!["value"]!);
        Assert.Equal(3, (int)info["weather"]!["temperature_C"]!);
        Assert.Equal("LPG", (string)info["fuel"]!);
        Assert.Equal(28, (double)info["coolant_at_start_C"]!);
        Assert.Equal(RecordingState.Finished, states[^1]);
    }
}

public class BrokenConnectionTests : RecordingTest
{
    [Theory]
    [InlineData(Trouble.Unplugged)]
    [InlineData(Trouble.VoltageDip)]
    public async Task After_a_break_it_continues_in_the_same_file_and_marks_the_gap(object trouble)
    {
        var car = new FakeCar { OnFast = n => n == 40 ? (Trouble)trouble : Trouble.None };
        var store = await Run(car, 5);
        var gap = store.Rows.FindIndex(r => r[8] == "disconnected" && r[5] == "connection");
        Assert.True(gap > 0);
        Assert.Equal("", store.Rows[gap][6]);
        Assert.Contains(store.Rows.Skip(gap), r => r[5] == "engine_speed" && r[8] == "ok");
        Assert.Equal(2, car.Connections);
        Assert.Equal(1, (int)JsonNode.Parse(store.Json)!["reconnects"]!);
    }
}

public class ForgottenStopTests : RecordingTest
{
    static async Task<MemoryStore> RunAlone(FakeCar car)
    {
        var store = new MemoryStore();
        await new Recording(car.Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia), TimeSpan.FromSeconds(6))
            .RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(40));
        return store;
    }

    [Fact]
    public async Task It_ends_by_itself_after_the_engine_stops_and_the_adapter_is_gone()
    {
        var car = new FakeCar();
        _ = Task.Delay(2000).ContinueWith(_ => car.EngineRuns = false);
        _ = Task.Delay(6500).ContinueWith(_ => { car.IgnitionOn = false; car.Connects = false; });
        var store = await RunAlone(car);
        var info = JsonNode.Parse(store.Json)!;
        Assert.StartsWith("by itself", (string)info["ended"]!);
        Assert.Equal("P0420", (string)info["state_at_end"]!["codes_stored"]!["codes"]![0]!);
    }

    [Fact]
    public async Task Hours_without_the_adapter_stay_one_row_and_one_event()
    {
        var store = await RunAlone(new FakeCar { Connects = false });
        Assert.Single(store.Rows);
        var only = Assert.Single(JsonNode.Parse(store.Json)!["events"]!.AsArray());
        Assert.True((int)only!["count"]! > 2);
    }

    [Fact]
    public async Task A_running_engine_keeps_it_recording_past_the_limit()
    {
        var car = new FakeCar();
        _ = Task.Delay(9000).ContinueWith(_ => car.EngineRuns = false);
        var store = await RunAlone(car);
        Assert.True(double.Parse(store.Rows[^1][2]) > 12000);
    }
}

public class BatteryTests : RecordingTest
{
    [Fact]
    public async Task The_dip_under_the_starter_is_caught()
    {
        var car = new FakeCar { EngineRuns = false, Volts = 12.1 };
        _ = Task.Delay(2500).ContinueWith(_ => car.Volts = 9.4);
        _ = Task.Delay(3300).ContinueWith(_ => { car.EngineRuns = true; car.Volts = 13.8; });
        var store = await Run(car, 5);
        var start = Assert.Single(JsonNode.Parse(store.Json)!["battery"]!["starts"]!.AsArray())!;
        Assert.Equal(9.4, (double)start["lowest_at_start_V"]!);
        Assert.True((int)start["readings"]! >= 5);
    }

    [Fact]
    public void An_engine_already_running_is_no_start()
    {
        var b = new BatteryWatch();
        b.Voltage(TimeSpan.FromSeconds(1), 13.8);
        b.Speed(TimeSpan.FromSeconds(2), 900);
        Assert.Null(b.LowestAtStart);
        Assert.Empty(b.Summary()["starts"]!.AsArray());
    }

    [Fact]
    public void Rest_charging_and_a_second_start_are_told_apart()
    {
        var b = new BatteryWatch();
        void At(double s, double rpm, double volts) { b.Speed(TimeSpan.FromSeconds(s), rpm); b.Voltage(TimeSpan.FromSeconds(s), volts); }
        for (var s = 1; s <= 20; s++) At(s, 0, 12.2);
        At(21, 250, 9.8); At(22, 900, 10.5); At(23, 900, 13.0);
        for (var s = 24; s <= 100; s++) At(s, 900, s < 50 ? 14.5 : 13.7);
        for (var s = 101; s <= 140; s++) At(s, 0, s < 131 ? 12.8 : 12.4);
        At(141, 300, 10.9); At(142, 800, 12);
        var sum = b.Summary();
        var starts = sum["starts"]!.AsArray();
        Assert.Equal(12.2, (double)starts[0]!["before_start_V"]!);
        Assert.Equal(9.8, (double)starts[0]!["lowest_at_start_V"]!);
        Assert.Equal(10.9, (double)starts[1]!["lowest_at_start_V"]!);
        Assert.Equal(13.7, (double)sum["charging_V"]!);
        Assert.Equal(12.4, (double)sum["after_stop_V"]!);
    }
}

public class NoteTests
{
    static readonly DateTimeOffset Saved = new(2026, 12, 27, 7, 30, 20, TimeSpan.FromHours(1));

    static Progress Car(RecordingState state) => new("drive-x", state, TimeSpan.FromSeconds(100), 0,
        new Dictionary<string, double> { ["engine_speed"] = 812.25 }, new Dictionary<string, double>());

    [Fact]
    public void It_carries_the_moment_of_the_first_letter_and_the_values_of_the_car()
    {
        var n = OwnerNote.Create(" Jerks \"a lot\", uphill\n", Saved.AddSeconds(-20), Saved, "drive-x", Car(RecordingState.Recording));
        n = JsonNode.Parse(n.ToJsonString())!.AsObject();
        Assert.Equal("Jerks \"a lot\", uphill", (string)n["text"]!);
        Assert.Equal(80, (double)n["typing_began_in_recording_s"]!);
        Assert.Equal(812.25, (double)n["values_from_car"]!["engine_speed"]!);
        Assert.Equal("drive-x-note-2026-12-27_07-30-20", OwnerNote.FileName("drive-x", Saved.DateTime));
    }

    [Fact]
    public void Stale_values_are_left_out()
    {
        Assert.Null(OwnerNote.Create("a", Saved, Saved, "drive-x", Car(RecordingState.Connecting))["values_from_car"]);
        Assert.Null(OwnerNote.Create("a", Saved, Saved, null, Car(RecordingState.Recording))["values_from_car"]);
        Assert.Equal("note-2026-12-27_07-30-20", OwnerNote.FileName(null, Saved.DateTime));
    }
}

public class DamagedReplyTests : RecordingTest
{
    [Fact] public Task Garbage() => BadReply(Trouble.Garbage, "parse_error");
    [Fact] public Task Truncated() => BadReply(Trouble.Truncated, "parse_error");
}

public class MissingReplyTests : RecordingTest
{
    [Fact] public Task NoData() => BadReply(Trouble.NoData, "no_data");
    [Fact] public Task Silent() => BadReply(Trouble.Silent, "timeout");
}

public class LimitedCarTests : RecordingTest
{
    [Fact]
    public async Task An_adapter_that_cannot_join_requests_is_read_one_by_one()
    {
        var store = await Run(new FakeCar { JoinsRequests = false }, 4);
        Assert.Contains(Of(store, "rear_sensor"), r => r[8] == "ok");
        Assert.Contains(Of(store, "coolant"), r => r[8] == "ok");
        Assert.Equal(1, store.Rows.GroupBy(r => r[3]).Max(g => g.Count()));
    }

    [Fact]
    public async Task Renault_values_the_unit_refuses_are_asked_once_and_listed()
    {
        var car = new FakeCar { KnowsRenault = false };
        var store = await Run(car, 3);
        Assert.Single(car.Received, c => c == "222841");
        Assert.Contains("refused, code 12", store.Json);
        Assert.Equal("unknown", (string)JsonNode.Parse(store.Json)!["fuel"]!);
        Assert.Contains(Of(store, "engine_speed"), r => r[8] == "ok");
    }

    [Fact]
    public async Task With_the_ignition_off_it_waits_and_then_starts_by_itself()
    {
        var car = new FakeCar { IgnitionOn = false };
        _ = Task.Delay(1500).ContinueWith(_ => car.IgnitionOn = true);
        Assert.NotEmpty(Of(await Run(car, 5), "engine_speed"));
    }

    [Fact]
    public async Task Killing_the_app_loses_at_most_a_second()
    {
        var path = Path.Combine(Path.GetTempPath(), $"obd-{Guid.NewGuid():N}.csv");
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
        var csv = new CsvLog(stream, "s");
        for (var i = 0; i < 30; i++) { csv.Write(csv.Elapsed, i, "0C", "engine_speed", i, "", "ok", ""); await Task.Delay(50); }
        var end = csv.Elapsed.TotalMilliseconds;
        // Read while the writer is still open and unflushed: what another process would find.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var last = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1].Split(',');
        Assert.Equal(10, last.Length);
        Assert.True(end - double.Parse(last[2]) < 1000);
        csv.Dispose();
        reader.Dispose();
        File.Delete(path);
    }
}

public class WeatherTests : RecordingTest
{
    [Fact]
    public async Task Failing_weather_does_not_touch_the_recording()
    {
        var store = await Run(new FakeCar(), 2.5, weather: _ => throw new HttpRequestException("no internet"));
        Assert.Contains(Of(store, "engine_speed"), r => r[8] == "ok");
        Assert.Contains("unknown: no internet", store.Json);
    }

    [Fact]
    public async Task Stuck_weather_does_not_hold_the_end_of_a_recording()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var store = await Run(new FakeCar(), 2, weather: _ => new TaskCompletionSource<JsonObject>().Task);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(9), watch.Elapsed.ToString());
        Assert.Contains("not found in time", store.Json);
        Assert.Contains("state_at_end", store.Json);
    }

    static string Report(int hours) => new JsonObject
    {
        ["hourly"] = new JsonObject
        {
            ["time"] = new JsonArray([.. Enumerable.Range(0, hours).Select(h => (JsonNode)new DateTime(2026, 12, 24).AddHours(h).ToString("yyyy-MM-dd'T'HH:mm"))]),
            ["temperature_2m"] = new JsonArray([.. Enumerable.Range(0, hours).Select(h => (JsonNode)(double)h)]),
            ["relative_humidity_2m"] = new JsonArray([.. Enumerable.Range(0, hours).Select(_ => (JsonNode)95)]),
            ["precipitation"] = new JsonArray([.. Enumerable.Range(0, hours).Select(_ => (JsonNode)0.5)]),
        },
    }.ToJsonString();

    [Fact]
    public void Weather_covers_the_hour_and_the_day_before()
    {
        var w = Weather.Summarize(Report(48), new DateTime(2026, 12, 25, 7, 30, 0))!;
        Assert.Equal(31, (double)w["temperature_C"]!);
        Assert.Equal(12, (double)w["precipitation_24h_mm"]!);
        Assert.Null(Weather.Summarize(Report(24), new DateTime(2026, 12, 25, 7, 30, 0)));
        Assert.Null(Weather.Summarize("{\"error\":true}", DateTime.UtcNow));
        Assert.Null(Weather.Summarize("<html>", DateTime.UtcNow));
    }

    [Fact]
    public void Only_a_rounded_position_is_sent() =>
        Assert.Contains("latitude=52.1&longitude=13.3&", Weather.Url(52.123456, 13.287654, new DateTime(2026, 12, 25)));

    [Fact]
    public void Only_adapters_are_tried_and_the_last_one_first()
    {
        PairedDevice[] paired = [new("JBL Tune", "1"), new("KONNWEI", "2"), new("Vgate iCar Pro", "3"), new("Watch", "4"), new("OBDII", "5")];
        Assert.Equal(["3", "2", "5"], AdapterChoice.Candidates(paired, "3").Select(d => d.Address));
        Assert.Empty(AdapterChoice.Candidates([new("JBL Tune", "1")], null));
    }
}
