using System.Text.Json.Nodes;

namespace ObdLogger.Tests;

public class ProfileTests
{
    static CarProfile Dacia => Cars.Dacia;
    static CarProfile Lada => Cars.Lada;

    [Fact]
    public void Every_car_is_complete_and_can_be_read_safely()
    {
        Assert.Equal(["Dacia Logan", "Lada 2112", "Other car"], Profiles.Cars.Select(c => c.Name));
        foreach (var car in Profiles.Cars)
        {
            Assert.NotNull(car.Find(CarProfile.EngineSpeed));
            Assert.Contains(car.Standard, s => s.Id == "0D");
            foreach (var s in car.Standard) Assert.True(CommandGuard.IsAllowed("01" + s.Id), s.Id);
            foreach (var s in car.Makers) Assert.True(CommandGuard.IsAllowed(s.Id), s.Id);
            foreach (var p in car.Protocols) Assert.True(CommandGuard.IsAllowed("ATSP" + p), p);
            if (car.IdentRequest is { } ident) Assert.True(CommandGuard.IsAllowed(ident));
            if (car.Protocols.Contains("6")) foreach (var group in car.Standard.GroupBy(s => s.Speed)) Assert.NotNull(Signals.JoinableOrder([.. group]));
            var names = car.Values.Where(v => v.HasNumber || v.IsMain).Select(v => v.RecordedAs).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            Assert.All(names, n => Assert.Matches("^[a-z0-9_]+$", n));
            Assert.Equal(car.Cares.Count, car.Cares.Select(c => c.Id).Distinct().Count());
            // A repair written down in a profile has to belong to something that is looked after.
            Assert.All(car.Entries, e => Assert.Contains(car.Cares, c => c.Id == e.Care));
        }
    }

    [Fact]
    public void A_later_layer_changes_only_what_it_says()
    {
        // The generic timing advance for everybody, Renault's own scale for its engine.
        Assert.Equal(7, Lada.Find("010E")!.Decode([0x8E])!.Value, 3);
        Assert.Equal(29.63, Dacia.Find("010E")!.Decode([0x8E])!.Value, 2);
        // Both have oil, each at its own distance and with its own note.
        var (d, l) = (Dacia.Cares.Single(c => c.Id == "oil"), Lada.Cares.Single(c => c.Id == "oil"));
        Assert.Equal((15000, 12, 10000, 12), (d.Km!.Value, d.Months!.Value, l.Km!.Value, l.Months!.Value));
        Assert.DoesNotContain("3.5 l", d.Note);
        Assert.Contains("3.5 l", l.Note);
    }

    [Fact]
    public void Equipment_and_engine_decide_what_a_car_has()
    {
        foreach (var id in new[] { "lpg_reducer", "air_conditioning", "power_steering", "key_battery", "valve_clearance" })
        {
            Assert.Contains(Dacia.Cares, c => c.Id == id);
            Assert.DoesNotContain(Lada.Cares, c => c.Id == id);
        }
        Assert.Contains(Lada.Cares, c => c.Id == "ignition_module");
        Assert.DoesNotContain(Lada.Values, v => v.IsMakers);
        Assert.Contains(Lada.Standard, s => s.Name == "air_flow");
        Assert.True(Dacia.AgmBattery);
        Assert.False(Lada.AgmBattery);
    }

    [Fact]
    public void What_the_dacia_had_before_the_profiles_it_has_still()
    {
        Assert.Equal(425, Dacia.Values.Count);
        Assert.Equal(66, Dacia.Cares.Count);
        Assert.Equal(["0C", "0B", "42", "06", "15", "14", "0E", "0D", "43", "11", "07", "05", "0F", "03"], Dacia.Standard.Select(s => s.Id));
        Assert.Equal(["222841", "222842", "222843", "222844", "222874", "2228AE", "2228B0"], Dacia.Makers.Select(s => s.Id));
    }

    [Fact]
    public void A_car_without_a_history_says_what_is_not_known()
    {
        var book = Maintenance.FromJson(Lada, """{"watched_things":[],"entries":[],"mileage":{},"told":{},"start_V":null,"misfires":null,"forecast_day":null,"forecast_C":null}""");
        var day = new DateOnly(2026, 12, 27);
        CareState Of(string id) => book.StateOf(book.Cares.First(c => c.Id == id), day);
        Assert.Null(book.MileageOn(day));
        Assert.Equal(Need.Now, Of("timing_belt").Need);
        // Nobody knows how far it went, so nobody can say the part is still young.
        Assert.Equal(Need.Look, Of("clutch").Need);
        Assert.Contains("not known", Of("clutch").Text);
    }

    static Garage Both(CarProfile expected, Dictionary<string, string>? prints = null) =>
        new(Profiles.Cars, expected, prints ?? [], _ => Choice.Nothing);

    [Fact]
    public void A_car_is_told_by_its_protocol_and_later_by_its_print()
    {
        Assert.Equal(Dacia, Both(Dacia).Recognize("6", "6:AA"));
        Assert.Equal(Lada, Both(Dacia).Recognize("5", "K:BB"));
        var met = new Dictionary<string, string> { [Dacia.Id] = "6:AA" };
        Assert.Equal(Dacia, Both(Lada, met).Recognize("6", "6:AA"));
        // Somebody else's car must not write into the Dacia's book.
        Assert.True(Both(Dacia, met).Recognize("6", "6:CC").Foreign);
        Assert.True(Both(Profiles.Unknown).Recognize("6", "6:AA").Foreign);
    }

    [Theory]
    [InlineData("8641F1", ReplyStatus.ParseError)]
    [InlineData("84F111410C2EE0E1\r\r", ReplyStatus.Ok)]
    [InlineData("84F111410C2EE0E2\r\r", ReplyStatus.ParseError)]             // a wrong sum
    [InlineData("85F111410C2EE0E2\r\r", ReplyStatus.ParseError)]             // a wrong length
    [InlineData("486B11410C2EE01F\r\r", ReplyStatus.Ok)]                     // ISO 9141-2
    [InlineData("BUS INIT: ...OK\r84F111410C2EE0E1\r\r", ReplyStatus.Ok)]
    [InlineData("84F111410C2EE0E1\r84F118410C0000DA\r\r", ReplyStatus.Ok)]   // the gearbox is not listened to
    [InlineData("83F1117F011217\r\r", ReplyStatus.Refused)]
    [InlineData("BUS INIT: ...ERROR\r\r", ReplyStatus.NoData)]
    [InlineData("7E804410C2EE0\r\r", ReplyStatus.ParseError)]
    public void K_line_replies(string text, ReplyStatus expected)
    {
        var r = ElmReply.Parse(text, 1, Bus.KLine);
        Assert.Equal(expected, r.Status);
        if (expected == ReplyStatus.Ok) Assert.Equal(3000, Signals.DecodeStandard(r.Payload, [Lada.Standard.Single(s => s.Id == "0C")])!["0C"]);
    }
}

public class OtherCarTests : RecordingTest
{
    static async Task<(MemoryStore Store, Recording Recording, FakeCar Car)> Run(FakeCar car, double seconds, Garage garage)
    {
        var store = new MemoryStore();
        var recording = new Recording(car.Connect, store, () => "test", _ => Task.FromResult(new JsonObject()), garage);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        await recording.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(seconds + 25));
        Assert.All(car.Received, c => Assert.True(CommandGuard.IsAllowed(c), c));
        return (store, recording, car);
    }

    static Garage All(CarProfile expected) => new(Profiles.Cars, expected, new Dictionary<string, string>(), _ => Choice.Nothing);
    static FakeCar OldLada() => new() { Protocol = "5" };

    [Fact]
    public async Task The_lada_is_recognized_even_when_the_dacia_was_expected()
    {
        var (store, recording, car) = await Run(OldLada(), 12, All(Cars.Dacia));
        Assert.Equal(Cars.Lada, recording.Car);
        var info = JsonNode.Parse(store.Json)!;
        Assert.Equal("Lada 2112", (string)info["car"]!);
        Assert.Equal("petrol", (string)info["fuel"]!);
        Assert.Equal(["P0335", "P0102", "P0300", "P1301"], info["state_at_start"]!["codes_stored"]!["codes"]!.AsArray().Select(c => (string)c!));
        Assert.Equal("P0335", (string)info["state_at_start"]!["freeze_frame"]!["02"]!["code"]!);
        Assert.Null(info["note_ignition_advance"]);
        Assert.Contains(Of(store, "engine_speed"), r => r[8] == "ok" && r[6] == "3000");
        // Nothing of Renault's is asked, and one request brings one value.
        Assert.DoesNotContain(car.Received, c => c.StartsWith("22") || c == "2180" || c.StartsWith("06"));
        Assert.DoesNotContain(car.Received, c => c.StartsWith("01") && c.Length > 5);
        Assert.DoesNotContain(recording.Summary.Lines(), l => l.Contains("petrol"));
    }

    [Fact]
    public async Task The_dacia_is_read_exactly_as_before()
    {
        var (_, recording, car) = await Run(new FakeCar(), 3, All(Cars.Dacia));
        Assert.Equal(Cars.Dacia, recording.Car);
        Assert.Equal(["ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATM0", "ATSP6", "ATSH7E0", "ATAT1", "0100"], car.Received.Take(10));
        Assert.Equal("6:BE3FB813", recording.Print);
    }

    [Fact]
    public async Task With_the_ignition_off_both_cars_are_waited_for()
    {
        var car = OldLada();
        car.IgnitionOn = false;
        _ = Task.Delay(4000).ContinueWith(_ => car.IgnitionOn = true);
        var (_, recording, _) = await Run(car, 14, All(Cars.Dacia));
        Assert.Equal(Cars.Lada, recording.Car);
        // Back on CAN the engine is addressed again.
        var sent = car.Received.ToList();
        var back = sent.LastIndexOf("ATSP6");
        Assert.True(back < 10 || sent[back + 1] == "ATSH7E0");
    }

    [Theory]
    [InlineData("6")]
    [InlineData("5")]
    public async Task An_unknown_car_is_found_by_the_adapter_and_gives_the_common_values(string protocol)
    {
        var (store, recording, car) = await Run(new FakeCar { Protocol = protocol }, 6, All(Profiles.Unknown));
        Assert.True(recording.Car!.Foreign);
        Assert.Contains(Of(store, "engine_speed"), r => r[8] == "ok");
        Assert.DoesNotContain(car.Received, c => c.StartsWith("22"));
    }

    [Fact]
    public async Task After_a_break_the_same_car_is_asked_at_once()
    {
        var car = OldLada();
        car.OnFast = n => n == 20 ? FakeCar.Trouble.Unplugged : FakeCar.Trouble.None;
        var (store, recording, _) = await Run(car, 12, All(Cars.Lada));
        Assert.Equal(2, car.Connections);
        var gap = store.Rows.FindIndex(r => r[8] == "disconnected" && r[5] == "connection");
        Assert.Contains(store.Rows.Skip(gap), r => r[5] == "engine_speed" && r[8] == "ok");
        Assert.DoesNotContain(car.Received, c => c == "ATSP6");
    }

    [Fact]
    public async Task The_check_of_values_goes_by_the_car_that_answered()
    {
        var check = new CarCheck(OldLada().Connect, All(Cars.Dacia));
        await check.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(Cars.Lada, check.Car);
        Assert.Equal(Cars.Lada.Values.Count(v => v.Safe), check.Results.Count);
        Assert.Equal(28, check.Results["0105"].Value);
    }
}
