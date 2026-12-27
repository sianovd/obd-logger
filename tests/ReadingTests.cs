using System.Text;

namespace ObdLogger.Tests;

public class ReadingTests
{
    static Signal S(string id) => Cars.Dacia.Standard.Concat(Cars.Dacia.Makers).Single(s => s.Id == id);

    [Fact]
    public void Engine_speed_of_the_known_example_is_3000()
    {
        var r = ElmReply.Parse("7E804410C2EE0\r\r", 1);
        Assert.Equal(3000, Signals.DecodeStandard(r.Payload, [S("0C")])!["0C"]);
    }

    [Fact]
    public void Joined_reply_over_several_frames_gives_every_value()
    {
        var fast = Cars.Dacia.Standard.Where(s => s.Speed == Speed.Fast).ToList();
        var text = new FakeCar().Answer("01" + string.Concat(fast.Select(s => s.Id)));
        var v = Signals.DecodeStandard(ElmReply.Parse(text, 1).Payload, fast)!;
        Assert.Equal(6, v.Count);
        Assert.Equal(3000, v["0C"]);
        Assert.Equal(14, v["42"], 3);
        Assert.Equal(0.355, v["15"], 3);
        Assert.Equal(3.906, v["06"], 3);
    }

    [Theory]
    [InlineData(null, ReplyStatus.Timeout)]
    [InlineData("NO DATA\r\r", ReplyStatus.NoData)]
    [InlineData("LV RESET\r\r", ReplyStatus.AdapterReset)]
    [InlineData("\r\rELM327 v1.5\r\r", ReplyStatus.AdapterReset)]
    [InlineData("7E804410C2E\r\r", ReplyStatus.ParseError)]
    [InlineData("7E8#4410C2EE0\r\r", ReplyStatus.ParseError)]
    [InlineData("7E81011410C2EE00B24\r7E82242368006850000\r\r", ReplyStatus.ParseError)]
    [InlineData("7E81011410C2EE00B24\r\r", ReplyStatus.ParseError)]
    [InlineData("7E8037F2212\r\r", ReplyStatus.ParseError)]
    [InlineData("CAN ERROR\r\r", ReplyStatus.ParseError)]
    [InlineData("?\r\r", ReplyStatus.ParseError)]
    [InlineData("", ReplyStatus.ParseError)]
    public void Bad_replies_never_become_a_value(string? text, ReplyStatus expected) =>
        Assert.Equal(expected, ElmReply.Parse(text, 1).Status);

    [Fact]
    public void Refusal_is_told_apart_and_a_pending_answer_is_waited_for()
    {
        Assert.Equal(0x12, ElmReply.Parse("7E8037F2212\r\r", 0x22).RefusalCode);
        var late = ElmReply.Parse("7E8037F2278\r7E8056228430102\r\r", 0x22);
        Assert.Equal(258, Signals.DecodeMakers(late.Payload, S("222843")));
    }

    [Fact]
    public void Renault_reply_to_another_request_is_not_accepted() =>
        Assert.Null(Signals.DecodeMakers([0x62, 0x28, 0x41, 0, 1], S("222843")));

    [Theory]
    [InlineData(0x04, 0x20, "P0420")]
    [InlineData(0x13, 0x00, "P1300")]
    [InlineData(0xC4, 0x01, "U0401")]
    public void Fault_codes_read_as_usual(byte high, byte low, string code) => Assert.Equal(code, Signals.FaultCode(high, low));
}

public class GuardTests
{
    [Theory]
    [InlineData("04")] [InlineData("0104")] [InlineData("08")] [InlineData("14FF00")] [InlineData("14FFFFFF")]
    [InlineData("1003")] [InlineData("1085")] [InlineData("10C0")] [InlineData("1101")] [InlineData("2701")]
    [InlineData("2E284100")] [InlineData("2F284103")] [InlineData("3001")] [InlineData("3101FF00")] [InlineData("3E00")]
    [InlineData("22F190")] [InlineData("222248")] [InlineData("222804")] [InlineData("22EF05")] [InlineData("2228415")] [InlineData("0104" + "1")] [InlineData("010C1")] [InlineData("222845")] [InlineData("2181")] [InlineData("010C\r04")] [InlineData("010C 04")]
    [InlineData("atz")] [InlineData("ATSH7E1")] [InlineData("ATPP2CSV")] [InlineData("")] [InlineData("01")]
    public void Anything_but_a_listed_read_is_refused(string command) => Assert.False(CommandGuard.IsAllowed(command));

    [Fact]
    public async Task The_channel_itself_refuses_it_before_a_byte_leaves()
    {
        var car = new FakeCar();
        var elm = new ElmChannel(await car.Connect(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => elm.SendAsync("04", TimeSpan.FromSeconds(1)));
        Assert.Empty(car.Received);
    }

    [Fact]
    public void Every_request_of_the_logger_is_allowed()
    {
        foreach (var s in Cars.Dacia.Standard) Assert.True(CommandGuard.IsAllowed("01" + s.Id), s.Id);
        foreach (var s in Cars.Dacia.Makers) Assert.True(CommandGuard.IsAllowed(s.Id), s.Id);
        foreach (var group in Cars.Dacia.Standard.GroupBy(s => s.Speed)) Assert.NotNull(Signals.JoinableOrder([.. group]));
    }

    [Fact]
    public void No_remainder_of_a_joined_request_clears_codes()
    {
        foreach (var group in Cars.Dacia.Standard.GroupBy(s => s.Speed))
        {
            var command = Signals.StandardCommand(Signals.JoinableOrder([.. group])!);
            for (var i = 1; i < command.Length; i++)
                Assert.False(command[i..].StartsWith("04") || command[i..].StartsWith("14") && command.Length - i >= 4, command[i..]);
        }
    }
}
