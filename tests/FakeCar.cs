using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;

namespace ObdLogger.Tests;

/// <summary>The control unit and its adapter; survives a lost connection like the real pair.</summary>
sealed class FakeCar
{
    public readonly ConcurrentQueue<string> Received = new();
    public bool JoinsRequests = true;
    public bool KnowsRenault = true;
    public bool IgnitionOn = true;
    public bool EngineRuns = true;
    public bool Connects = true;
    public double Volts = 12.6;
    public int Connections;
    /// <summary>Whether the adapter takes the number of expected frames after a request.</summary>
    public bool KnowsCount = true;
    /// <summary>Changing values for trying the screens, keyed by the request.</summary>
    public Func<string, byte[]?>? Live;
    /// <summary>Called with the running number of the engine-speed request.</summary>
    public Func<int, Trouble> OnFast = _ => Trouble.None;
    /// <summary>The only one the car answers to: 6 is CAN, 5 the older K-Line.</summary>
    public string Protocol = "6";
    public byte[] Supports = [0xBE, 0x3F, 0xB8, 0x13];
    bool KLine => Protocol is "3" or "4" or "5";
    string set = "";
    int fast;

    public enum Trouble { None, Unplugged, VoltageDip, Garbage, Truncated, NoData, Silent }

    public Task<ILink> Connect(CancellationToken _) { Connections++; if (!Connects) throw new LinkLostException("The adapter does not reply."); return Task.FromResult<ILink>(new FakeLink(this)); }

    static readonly Dictionary<string, byte[]> Values = new()
    {
        ["00"] = [0xBE, 0x3F, 0xB8, 0x13], ["20"] = [0x80, 0x01, 0x80, 0x01], ["40"] = [0x60, 0x00, 0x00, 0x00],
        ["0C"] = [0x2E, 0xE0], ["0B"] = [36], ["42"] = [0x36, 0xB0], ["06"] = [0x85], ["14"] = [90, 0x80], ["15"] = [71, 0xFF],
        ["0E"] = [0x8E], ["0D"] = [0], ["43"] = [0x00, 0x50], ["11"] = [0x20], ["07"] = [0x7E], ["05"] = [68], ["0F"] = [50], ["03"] = [2, 0],
    };

    /// <summary>Made-up values that move, only for trying the screens.</summary>
    public static FakeCar Moving()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[] Two(double v) => [(byte)((int)v >> 8), (byte)(int)v];
        return new FakeCar
        {
            Volts = 13.8,
            Live = c =>
            {
                var t = clock.Elapsed.TotalSeconds;
                var push = Math.Max(0, Math.Sin(t / 4));
                return c switch
                {
                    "010C" => Two((900 + 2200 * push) * 4),
                    "010B" => [(byte)(32 + 55 * push)],
                    "010D" => [(byte)(20 + 40 * push)],
                    "0114" => [(byte)(90 + 80 * Math.Sin(t * 5)), 0x80],
                    "0115" => [(byte)(120 + 12 * Math.Sin(t / 2)), 0xFF],
                    "0106" => [(byte)(128 + 6 * Math.Sin(t))],
                    "0105" => [(byte)Math.Min(130, 60 + t / 2)],
                    "222841" or "222842" or "222844" or "222874" => Two(2),
                    "222843" => Two(2 + (int)(t / 25)),
                    "222006" => [3, (byte)(0x30 + (int)(t / 12)), 0x59],
                    "222007" => Two((60 + 273 + t / 10) * 10),
                    "222005" => Two(1385),
                    _ => null,
                };
            },
        };
    }

    public string? Answer(string c)
    {
        Received.Enqueue(c);
        if (c == "ATZ") return "\r\rELM327 v1.5\r\r";
        if (c == "ATRV") return $"{Volts:0.0}V\r\r".Replace(',', '.');
        if (c == "ATDPN") return $"A{set}\r\r";
        if (c.StartsWith("ATSP")) set = c[4..];
        if (c.StartsWith("AT")) return "OK\r\r";
        if (c.Length % 2 == 1)
        {
            if (!KnowsCount) return "?\r\r";
            c = c[..^1];
        }
        if (!IgnitionOn) return set is "3" or "4" or "5" ? "BUS INIT: ...ERROR\r\r" : "NO DATA\r\r";
        if (set is "0" or "") set = Protocol;
        if (set != Protocol) return set == "6" ? "CAN ERROR\r\r" : "BUS INIT: ...ERROR\r\r";
        if (c.Length == 6 && Live?.Invoke(c) is { } live) return Frames([0x62, Convert.ToByte(c[2..4], 16), Convert.ToByte(c[4..], 16), .. live]);
        if (c.StartsWith("010C"))
            switch (OnFast(++fast))
            {
                case Trouble.Unplugged: return null;
                case Trouble.VoltageDip: return "LV RESET\r\r";
                case Trouble.Garbage: return "7E8#4410C\r\r";
                case Trouble.Truncated: return "7E8101 1410C2E\r\r";
                case Trouble.NoData: return "NO DATA\r\r";
                case Trouble.Silent: return "";
            }
        if (c.StartsWith("01"))
        {
            var ids = Enumerable.Range(1, c.Length / 2 - 1).Select(i => c.Substring(i * 2, 2)).ToList();
            if (ids.Count > 1 && (KLine || !JoinsRequests)) return "NO DATA\r\r";
            if (ids.Any(i => !Values.ContainsKey(i) && Live?.Invoke("01" + i) is null)) return "NO DATA\r\r";
            return Frames([0x41, .. ids.SelectMany(i => (byte[])[Convert.ToByte(i, 16), .. i == "0C" && !EngineRuns ? [0, 0] : i == "00" ? Supports : Live?.Invoke("01" + i) ?? Values[i]])]);
        }
        if (KLine) return c switch
        {
            // Four codes, so two messages.
            "03" => Lines([0x43, 0x03, 0x35, 0x01, 0x02, 0x03, 0x00], [0x43, 0x13, 0x01, 0, 0, 0, 0]),
            "07" => Lines([0x47, 0, 0, 0, 0, 0, 0]),
            "020200" => Lines([0x42, 2, 0, 0x03, 0x35]),
            _ => "NO DATA\r\r",
        };
        return c switch
        {
            "03" => Frames([0x43, 1, 0x04, 0x20]),
            "07" => Frames([0x47, 0]),
            "0A" => Frames([0x4A, 1, 0x04, 0x20]),
            "020200" => Frames([0x42, 2, 0, 0x13, 0x00]),
            "0600" => Frames([0x46, 0, 0x80, 0, 0, 1]),
            "0601" => Frames([0x46, 1, 0x0A, 0x0B, 0, 42, 0, 0, 0, 150]),
            "0620" => Frames([0x46, 0x20, 0, 0, 0, 0]),
            "222843" when KnowsRenault => Frames([0x62, 0x28, 0x43, 0x01, 0x02]),
            _ when c.StartsWith("2228") && KnowsRenault => Frames([0x62, 0x28, Convert.ToByte(c[4..], 16), 0x01, .. c.EndsWith("AE") || c.EndsWith("B0") ? Array.Empty<byte>() : [0]]),
            _ when c.StartsWith("22") => Frames([0x7F, 0x22, 0x12]),
            _ => "NO DATA\r\r",
        };
    }

    static string Lines(params byte[][] messages) => string.Concat(messages.Select(m =>
    {
        byte[] line = [(byte)(0x80 | m.Length), 0xF1, 0x11, .. m];
        return Convert.ToHexString([.. line, (byte)line.Sum(b => b)]) + "\r";
    })) + "\r";

    string Frames(byte[] m)
    {
        if (KLine) return Lines(m);
        if (m.Length <= 7) return "7E8" + (m.Length.ToString("X2") + Convert.ToHexString(m)).PadRight(16, '0') + "\r\r";
        var text = new StringBuilder($"7E81{m.Length:X3}{Convert.ToHexString(m[..6])}\r");
        for (int at = 6, n = 1; at < m.Length; at += 7, n++)
            text.Append($"7E82{n & 15:X}{Convert.ToHexString(m[at..Math.Min(at + 7, m.Length)]).PadRight(14, '0')}\r");
        return text.Append('\r').ToString();
    }

    sealed class FakeLink(FakeCar car) : ILink
    {
        readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
        public ChannelReader<byte[]> Incoming => incoming.Reader;
        public Task WriteAsync(byte[] data)
        {
            var text = Encoding.ASCII.GetString(data).TrimEnd('\r');
            if (text == "") { incoming.Writer.TryWrite(">"u8.ToArray()); return Task.CompletedTask; }
            var answer = car.Answer(text);
            if (answer is null) incoming.Writer.TryComplete();
            else if (answer != "")
            {
                // The reply arrives in pieces, as it does over Bluetooth.
                var bytes = Encoding.ASCII.GetBytes(answer + ">");
                _ = Task.Run(async () =>
                {
                    // Without the number of frames it waits whether more will come.
                    await Task.Delay(text.StartsWith("AT") || text.Length % 2 == 1 ? 5 : 20);
                    foreach (var piece in bytes.Chunk(9)) incoming.Writer.TryWrite(piece);
                });
            }
            return Task.CompletedTask;
        }
        public void Dispose() => incoming.Writer.TryComplete();
    }
}

sealed class MemoryStore : IRecordingStore
{
    public readonly MemoryStream Csv = new();
    public string Json = "";
    public Stream CreateCsv(string name) => Csv;
    public void WriteInfo(string name, string json) => Json = json;
    public List<string[]> Rows => Encoding.UTF8.GetString(Csv.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Split(',')).ToList();
}
