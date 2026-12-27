using System.Text.Json.Nodes;

namespace ObdLogger;

public enum Ability { Untried, Yes, RawOnly, No, NoAnswer }

public sealed record Checked(Ability Ability, double? Value, string Raw);

public sealed record CheckProgress(string Step, int Done, int Total, bool Finished);

/// <summary>Asks for every known value once and remembers which ones the car gave.</summary>
public sealed class CarCheck(Func<CancellationToken, Task<ILink>> connect, Garage garage)
{
    const int MostReconnects = 5;

    public Dictionary<string, Checked> Results { get; } = [];
    public event Action<CheckProgress>? Changed;
    /// <summary>Known since the car first answered.</summary>
    public CarProfile? Car { get; private set; }
    public string Print { get; private set; } = "";

    public async Task RunAsync(CancellationToken stop)
    {
        var waiting = new Queue<CarValue>(garage.Expected.Values.Where(v => v.Safe));
        var total = waiting.Count;
        string? protocol = null;
        HashSet<string>? supported = null;
        void Report(string step) => Changed?.Invoke(new(step, total - waiting.Count, total, false));

        for (var losses = 0; Car is null || waiting.Count > 0; losses++)
        {
            Report(Say.It("Connecting to the adapter"));
            ILink? link = null;
            try
            {
                link = await connect(stop);
                var elm = new ElmChannel(link);
                IReadOnlyList<string> expected = protocol is null ? garage.Expected.Protocols : [protocol];
                await Adapter.SetUpAsync(elm, expected[0], stop);
                Report(Say.It("The adapter answers. Switch the ignition on"));
                (protocol, var first) = await Adapter.WaitForCarAsync(elm, expected, Car is null ? garage.OtherProtocols : [], null, stop);
                if (Car is null)
                {
                    Print = Garage.PrintOf(protocol, first);
                    Car = garage.Recognize(protocol, Print);
                    waiting = new(Car.Values.Where(v => v.Safe));
                    total = waiting.Count;
                }
                supported ??= await Adapter.SupportedAsync(elm, first, 0x40, [], stop);
                while (waiting.TryPeek(out var value))
                {
                    Report(Say.It("Trying the values"));
                    if (!value.IsMakers && !supported.Contains(value.Id[2..])) Results[value.Id] = new(Ability.No, null, "not in the list of the unit");
                    else Results[value.Id] = await TryAsync(elm, value, stop);
                    waiting.Dequeue();
                }
            }
            catch (Exception e) when (e is LinkLostException or IOException or TimeoutException)
            {
                if (losses >= MostReconnects && Results.Count > 0) throw;
                await Task.Delay(TimeSpan.FromSeconds(1), stop);
            }
            finally { link?.Dispose(); }
        }
        Changed?.Invoke(new(Say.It("Done"), total, total, true));
    }

    static async Task<Checked> TryAsync(ElmChannel elm, CarValue value, CancellationToken stop)
    {
        var reply = await Adapter.AskAsync(elm, value.Id, stop);
        if (reply.Status is ReplyStatus.NoData or ReplyStatus.Timeout or ReplyStatus.ParseError) reply = await Adapter.AskAsync(elm, value.Id, stop);
        if (reply.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted.");
        var raw = Adapter.Describe(reply);
        if (reply.Status == ReplyStatus.Refused) return new(Ability.No, null, raw);
        if (reply.Status != ReplyStatus.Ok) return new(Ability.NoAnswer, null, raw);
        var name = Convert.FromHexString(value.Id[2..]);
        if (!reply.Payload.AsSpan(1).StartsWith(name)) return new(Ability.NoAnswer, null, raw);
        var number = value.Decode(reply.Payload.AsSpan(1 + name.Length));
        return new(number is null ? Ability.RawOnly : Ability.Yes, number, raw);
    }

    public static JsonObject ToJson(CarProfile car, IReadOnlyDictionary<string, Checked> results, DateTime at)
    {
        var values = new JsonObject();
        foreach (var v in car.Values)
        {
            var r = results.GetValueOrDefault(v.Id);
            values[v.Id] = new JsonObject
            {
                ["name"] = v.Name, ["group"] = v.Group,
                ["state"] = !v.Safe ? v.Private ? "private, not read" : "not read for safety" : r?.Ability.ToString() ?? "Untried",
                ["value"] = r?.Value is { } n ? Math.Round(n, 4) : null, ["unit"] = v.Unit, ["raw"] = r?.Raw,
            };
        }
        return new JsonObject { ["car"] = car.Name, ["time"] = at.ToString("yyyy-MM-dd'T'HH:mm:ss"), ["values"] = values };
    }

    public static Dictionary<string, Checked> FromJson(string json)
    {
        var found = new Dictionary<string, Checked>();
        if (Former.Json(JsonNode.Parse(json))?["values"] is not JsonObject values) return found;
        foreach (var (id, v) in values)
            if (Enum.TryParse<Ability>((string?)v?["state"], out var ability) && ability != Ability.Untried)
                found[id] = new(ability, (double?)v!["value"], (string?)v["raw"] ?? "");
        return found;
    }
}
