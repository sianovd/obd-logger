using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using static ObdLogger.Tests.FakeCar;

namespace ObdLogger.Tests;

/// <summary>What counts as strange, and above all what does not.</summary>
public class AlertTests(Xunit.Abstractions.ITestOutputHelper output)
{
    static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    static DriveSummary Running(double from = 0, double to = 100)
    {
        var d = new DriveSummary();
        for (var s = from; s <= to; s++) d.Value("engine_speed", S(s), 1500);
        return d;
    }

    static string[] Ids(DriveSummary d) => [.. d.Alerts.All.Select(a => a.Id)];

    [Fact]
    public void Heat_counts_only_when_it_lasts_and_is_told_once()
    {
        var d = Running();
        d.Value("coolant", S(100), 120);
        Assert.Empty(d.Alerts.All);
        foreach (var s in (double[])[105, 110, 115]) d.Value("coolant", S(s), 112);
        var alert = Assert.Single(d.Alerts.All);
        Assert.True(alert.Urgent);
        Assert.Contains(d.Lines(), l => l.Contains("The engine is overheating (1:45"));
    }

    [Theory]
    [InlineData(12.0, "not_charging")]
    [InlineData(15.6, "overcharging")]
    [InlineData(13.1, null)]
    [InlineData(14.8, null)]
    public void Charging(double volts, string? expected)
    {
        var d = Running();
        for (var s = 101; s < 160; s += 5) { d.Value("engine_speed", S(s), 1500); d.Value("adapter_voltage", S(s), volts); }
        Assert.Equal(expected is null ? [] : [expected], Ids(d));
    }

    [Fact]
    public void Misfires_on_a_closing_throttle_are_normal_and_the_others_are_not()
    {
        DriveSummary Drive(bool closes)
        {
            var d = Running();
            d.Value("speed", S(100), 60);
            for (var i = 0; i < 6; i++)
            {
                var at = 101 + i * 5;
                d.Value("intake_pressure", S(at), 80);
                d.Value("intake_pressure", S(at + 1), closes ? 30 : 80);
                d.Value("misfires_cylinder_3", S(at + 1.1), i);
            }
            return d;
        }
        Assert.Empty(Drive(true).Alerts.All);
        Assert.Equal(["misfiring"], Ids(Drive(false)));
    }

    [Fact]
    public void Dying_and_nearly_dying_are_told_apart_from_the_key()
    {
        var d = Running();
        foreach (var (s, rpm) in new[] { (101, 480), (102, 900), (106, 500), (107, 950) }) d.Value("engine_speed", S(s), rpm);
        Assert.Equal(["nearly_stalls"], Ids(d));
        var parked = Running();
        parked.Value("speed", S(100), 0);
        foreach (var (s, rpm) in new[] { (101, 400), (102, 0) }) parked.Value("engine_speed", S(s), rpm);
        Assert.Empty(parked.Alerts.All);
        var rolling = Running();
        rolling.Value("speed", S(100), 50);
        rolling.Value("engine_speed", S(101), 0);
        Assert.Equal(["died"], Ids(rolling));
    }

    [Fact]
    public void The_lamp_test_with_the_engine_standing_is_no_warning()
    {
        var d = new DriveSummary();
        d.Value("engine_speed", S(1), 0);
        d.Value("engine_lamp", S(1), 2);
        Assert.Empty(d.Alerts.All);
        d.Value("engine_speed", S(2), 900);
        d.Value("engine_lamp", S(3), 3);
        Assert.Empty(d.Alerts.All);
        d.Value("engine_lamp", S(4), 2);
        Assert.Equal(["lamp_blinking"], Ids(d));
    }

    [Fact]
    public void Old_troubles_are_silent_and_new_ones_are_told()
    {
        static JsonArray Test(int value) => [new JsonObject { ["monitor"] = "21", ["test"] = "0A", ["unit"] = "20", ["value"] = value, ["minimum"] = 0, ["maximum"] = 6 }];
        var first = new DriveAlerts();
        first.Known(null);
        first.Codes(S(1), ["P0420"], []);
        first.SelfTests(S(1), Test(17));
        first.Learned();
        Assert.Empty(first.All);
        first.Codes(S(60), ["P0420"], ["P0301"]);
        Assert.Equal("code:P0301", Assert.Single(first.All).Id);

        var next = new DriveAlerts();
        next.Known(first.Lasting);
        next.Codes(S(1), ["P0301", "P0420"], []);
        next.SelfTests(S(1), Test(17));
        Assert.Empty(next.All);
        // A repaired trouble that comes back is news again.
        next.SelfTests(S(2), Test(3));
        Assert.DoesNotContain("test:21/0A", next.Lasting);
        Assert.Equal(first.All, DriveAlerts.Told(JsonNode.Parse(new JsonObject { ["language"] = "en", ["warnings"] = first.ToJson() }.ToJsonString()), []));
    }

    static string Private([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "private", "recordings");

    /// <summary>The owner's own drives stay out of the repository, so elsewhere this checks nothing.</summary>
    [Fact]
    public void No_real_drive_raises_a_false_alarm()
    {
        if (!Directory.Exists(Private())) return;
        foreach (var path in Directory.GetFiles(Private()))
        {
            if (path.EndsWith(".csv")) Check(File.OpenRead(path));
            else if (path.EndsWith(".zip"))
            {
                using var zip = ZipFile.OpenRead(path);
                foreach (var e in zip.Entries.Where(e => e.Name.EndsWith(".csv"))) Check(e.Open());
            }
            void Check(Stream s)
            {
                using var reader = new StreamReader(s);
                var drive = History.FromCsv(reader).Summary;
                var told = drive.Alerts.All;
                output.WriteLine($"{Path.GetFileName(path)}: {drive.Running.TotalMinutes:0} min, rear sensor {drive.Sensors.Share} %, {drive.Warmth.Told(drive.TopCoolant)}");
                Assert.True(told.Count == 0, $"{Path.GetFileName(path)}: {string.Join("; ", told)}");
            }
        }
    }
}

public class WarmthTests
{
    static DriveSummary Drive(int minutes, Func<double, double> coolant)
    {
        var d = new DriveSummary();
        for (var s = 0; s <= minutes * 60; s++)
        {
            d.Value("engine_speed", TimeSpan.FromSeconds(s), 2000);
            d.Value("coolant", TimeSpan.FromSeconds(s), coolant(s / 60.0));
        }
        return d;
    }

    [Fact]
    public void A_short_drive_does_not_warm_the_engine()
    {
        var d = Drive(5, m => 10 + 8 * m);
        Assert.Contains("The engine is warming up: 50 °C", d.Warmth.Now);
        Assert.Contains("did not warm up: 50 °C at most", d.Warmth.Told(d.TopCoolant));
    }

    [Fact]
    public void The_oil_follows_the_coolant()
    {
        static double Coolant(double m) => Math.Min(85, 10 + 8 * m);
        var half = Drive(15, Coolant);
        Assert.Equal(8.75, half.Warmth.Took!.Value.TotalMinutes, 0.1);
        Assert.Contains("probably did not get warm", half.Warmth.Told(half.TopCoolant));
        Assert.Contains("probably the oil too", Drive(40, Coolant).Warmth.Now);
    }

    [Fact]
    public void Cooling_down_starts_it_again() =>
        Assert.Contains("cold", Drive(30, m => m < 25 ? 85 : 40).Warmth.Now);
}

public class AdviceTests
{
    [Fact]
    public void A_new_fault_says_what_to_check()
    {
        var a = new DriveAlerts();
        a.Known([]);
        a.Codes(TimeSpan.Zero, ["P0302", "P0420", "P1999"], []);
        Assert.Contains("Cylinder 2 misfires. First the spark plug", a.All[0].Text);
        Assert.Contains("Do not buy a catalyst right away", a.All[1].Text);
        Assert.Contains("It is not known here", a.All[2].Text);
    }
}

public class VacuumTests
{
    static DriveSummary Idling(double kpa, double coolant = 85, double speed = 0, bool gas = false, double cooling = 0, VacuumHistory? before = null, string[]? known = null)
    {
        var d = new DriveSummary { VacuumBefore = before ?? VacuumHistory.None };
        d.Alerts.Known(known ?? []);
        d.Value("engine_speed", TimeSpan.Zero, 0);
        d.Value("intake_pressure", TimeSpan.Zero, 99);
        d.Value("on_lpg", TimeSpan.Zero, gas ? 1 : 0);
        d.Value("raised_idle_for_air_conditioning", TimeSpan.Zero, cooling);
        for (var s = 1.0; s < 20; s += 0.2)
        {
            var at = TimeSpan.FromSeconds(s);
            d.Value("engine_speed", at, 740);
            d.Value("speed", at, speed);
            d.Value("coolant", at, coolant);
            d.Value("intake_pressure", at, kpa);
        }
        return d;
    }

    static readonly VacuumHistory Weakening = new([67, 68, 66, 67, 68, 60, 59], []);

    [Fact]
    public void A_warm_idling_engine_is_measured()
    {
        var d = Idling(32);
        Assert.Equal(67, d.Vacuum.Petrol);
        Assert.Null(d.Vacuum.Gas);
        Assert.Contains(d.Lines(), l => l.Contains("67 kPa on petrol"));
        Assert.Equal(67, Idling(32, gas: true).Vacuum.Gas);
    }

    [Fact]
    public void Cold_moving_or_cooling_the_cabin_does_not_count()
    {
        Assert.Null(Idling(32, coolant: 60).Vacuum.Petrol);
        Assert.Null(Idling(32, speed: 5).Vacuum.Petrol);
        Assert.Null(Idling(32, cooling: 100).Vacuum.Petrol);
    }

    [Fact]
    public void The_third_worse_drive_in_a_row_warns_once()
    {
        Assert.Contains(Idling(39, before: Weakening).Alerts.All, a => a.Id == IdleVacuum.Trouble);
        Assert.Empty(Idling(39, before: Weakening, known: [IdleVacuum.Trouble]).Alerts.All);
    }

    [Fact]
    public void One_bad_drive_or_too_few_of_them_say_nothing()
    {
        Assert.Empty(Idling(39, before: new([67, 68, 66, 67, 68, 67, 59], [])).Alerts.All);
        Assert.Empty(Idling(39, before: new([67, 60, 59], [])).Alerts.All);
        Assert.Empty(Idling(32, before: Weakening).Alerts.All);
    }

    [Fact]
    public void A_drive_without_idling_keeps_the_trouble_and_a_good_one_clears_it()
    {
        Assert.Contains(IdleVacuum.Trouble, Idling(39, coolant: 40, known: [IdleVacuum.Trouble]).Alerts.Lasting);
        Assert.DoesNotContain(IdleVacuum.Trouble, Idling(32, before: Weakening, known: [IdleVacuum.Trouble]).Alerts.Lasting);
    }

    [Fact]
    public void The_drives_that_say_what_is_normal_are_never_forgotten()
    {
        var saved = "";
        for (var i = 0; i < 50; i++) saved = IdleVacuum.Write(IdleVacuum.Read(saved), 70.5 - i);
        var read = IdleVacuum.Read(saved);
        Assert.Equal(30, read.Count);
        Assert.Equal([70.5, 69.5, 68.5, 67.5, 66.5], read.Take(5));
        Assert.Equal(21.5, read[^1]);
    }
}

public class CatalystTests
{
    static int? Share(double rearSwing)
    {
        var d = new DriveSummary();
        for (var s = 0.0; s < 120; s += 0.2)
        {
            var at = TimeSpan.FromSeconds(s);
            d.Value("speed", at, 80);
            d.Value("coolant", at, 85);
            d.Value("intake_pressure", at, 60);
            d.Value("front_sensor", at, 0.45 + 0.3 * Math.Sin(s * 5));
            d.Value("rear_sensor", at, 0.6 + rearSwing * Math.Sin(s * 5));
        }
        return d.Sensors.Share;
    }

    [Fact]
    public void A_calm_rear_sensor_and_a_copying_one_are_told_apart()
    {
        Assert.InRange(Share(0.02)!.Value, 5, 9);
        Assert.InRange(Share(0.28)!.Value, 90, 96);
    }

    [Fact]
    public void Finished_tests_of_the_drive()
    {
        // The Dacia answered 00 77 21 21 with the engine standing.
        Assert.Equal("""{"catalyst":"waiting","sensors":"waiting"}""", Signals.TestsOfDrive(0x21, 0x21).ToJsonString());
        Assert.Equal("""{"catalyst":"done","sensors":"waiting"}""", Signals.TestsOfDrive(0x21, 0x20).ToJsonString());
    }

    /// <summary>The result is what the owner waits for, so it is read right after the test, not minutes later.</summary>
    [Fact]
    public async Task The_result_is_read_as_soon_as_the_test_is_over()
    {
        var done = false;
        var car = new FakeCar();
        var live = car.Live;
        car.Live = c => c == "0141" ? [0, 0x77, 0x21, (byte)(done ? 0x20 : 0x21)] : live?.Invoke(c);
        var recording = new Recording(car.Connect, new MemoryStore(), () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia));
        using var stop = new CancellationTokenSource();
        var run = recording.RunAsync(stop.Token);
        await Task.Delay(8000);
        var before = car.Received.Count(c => c.StartsWith("0600"));
        done = true;
        for (var i = 0; i < 45 && car.Received.Count(c => c.StartsWith("0600")) == before; i++) await Task.Delay(1000);
        Assert.True(car.Received.Count(c => c.StartsWith("0600")) > before);
        stop.Cancel();
        await run;
    }
}

/// <summary>Nobody presses anything: drives begin and end by themselves.</summary>
public class WatchTests : RecordingTest
{
    static readonly Patience Quick = new(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(400));

    static CarWatch Watch(FakeCar car, List<TimeSpan>? pauses = null) =>
        new(car.Connect, () => Garage.Of(Cars.Dacia), Quick, (t, c) => { lock (pauses ??= []) pauses.Add(t); return Task.Delay(t, c); });

    [Fact]
    public async Task It_waits_for_the_adapter_and_then_for_the_ignition()
    {
        var car = new FakeCar { Connects = false, IgnitionOn = false };
        var pauses = new List<TimeSpan>();
        var next = Watch(car, pauses).NextAsync(false, default);
        await Task.Delay(500);
        Assert.False(next.IsCompleted);
        car.Connects = true;
        await Task.Delay(700);
        Assert.False(next.IsCompleted);
        car.IgnitionOn = true;
        using var link = await next.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains(Quick.Away, pauses);
    }

    [Fact]
    public async Task A_parked_car_is_left_alone()
    {
        var car = new FakeCar { IgnitionOn = false };
        var pauses = new List<TimeSpan>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Watch(car, pauses).NextAsync(false, stop.Token));
        Assert.Contains(Quick.Parked, pauses);
        Assert.DoesNotContain(Quick.Away, pauses);
    }

    [Fact]
    public async Task After_a_drive_the_ignition_alone_begins_no_other()
    {
        var car = new FakeCar { EngineRuns = false };
        var next = Watch(car).NextAsync(true, default);
        await Task.Delay(2500);
        Assert.False(next.IsCompleted);
        car.EngineRuns = true;
        (await next.WaitAsync(TimeSpan.FromSeconds(10))).Dispose();
    }

    [Fact]
    public async Task Rare_values_are_read_too_and_those_the_car_refuses_are_dropped()
    {
        var known = Cars.Dacia.Values.Where(v => v is { IsMain: false, Safe: true, HasNumber: true, ReadByDefault: false, IsMakers: true }).ToList();
        var good = known.First(v => v.Id.StartsWith("2228"));
        var bad = known.First(v => !v.Id.StartsWith("2228"));
        var car = new FakeCar { Live = c => c == good.Id ? [0, 0, 0, 0] : null };
        var store = new MemoryStore();
        var recording = new Recording(car.Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia, Choice.Nothing with { Rare = [good, bad] }));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        await recording.RunAsync(stop.Token);
        Assert.Contains(Of(store, good.RecordedAs), r => r[8] == "ok");
        Assert.Contains(bad.Id, JsonNode.Parse(store.Json)!["values_unsupported"]!.ToJsonString());
        Assert.InRange(car.Received.Count(c => c.StartsWith(bad.Id)), 1, 3);
    }

    [Fact]
    public async Task Bytes_nobody_understands_yet_and_what_the_phone_feels_are_kept()
    {
        var unknown = Cars.Dacia.Find("222864")!;
        Assert.False(unknown.HasNumber);
        Assert.Contains(unknown, Choice.From(Cars.Dacia, new Dictionary<string, bool>(), _ => null).Rare);
        var car = new FakeCar { Live = c => c == unknown.Id ? [0x98, 0x9F, 0xA2] : null };
        var store = new MemoryStore();
        var recording = new Recording(car.Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia, Choice.Nothing with { Rare = [unknown] }));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var run = recording.RunAsync(stop.Token);
        await Task.Delay(1000);
        recording.Outside("shaking", 0.25, "m/s2", "1;2;981 3;4;980");
        await run;
        Assert.Contains(Of(store, unknown.RecordedAs), r => r[8] == "raw" && r[9].Contains("989FA2"));
        Assert.True(Of(store, unknown.RecordedAs).Count() > 1);
        var felt = Assert.Single(Of(store, "shaking"));
        Assert.Equal(("0.25", "ok", "1;2;981 3;4;980"), (felt[6], felt[8], felt[9]));
    }

    [Fact]
    public async Task What_a_sudden_loss_of_power_leaves_behind_is_complete()
    {
        var store = new MemoryStore();
        var car = new FakeCar();
        var recording = new Recording(car.Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), Garage.Of(Cars.Dacia));
        using var stop = new CancellationTokenSource();
        var run = recording.RunAsync(stop.Token);
        await Task.Delay(8000);
        var info = JsonNode.Parse(store.Json)!;
        stop.Cancel();
        await run;
        Assert.StartsWith("interrupted", (string)info["ended"]!);
        Assert.NotNull(info["state_at_start"]);
        Assert.NotEmpty(info["summary"]!["sentences"]!.AsArray());
    }
}
