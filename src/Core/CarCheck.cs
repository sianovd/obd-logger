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
            Report("Připojuji se k adaptéru");
            ILink? link = null;
            try
            {
                link = await connect(stop);
                var elm = new ElmChannel(link);
                IReadOnlyList<string> expected = protocol is null ? garage.Expected.Protocols : [protocol];
                await Adapter.SetUpAsync(elm, expected[0], stop);
                Report("Adaptér odpovídá. Zapni zapalování");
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
                    Report("Zkouším hodnoty");
                    if (!value.IsMakers && !supported.Contains(value.Id[2..])) Results[value.Id] = new(Ability.No, null, "neni v seznamu jednotky");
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
        Changed?.Invoke(new("Hotovo", total, total, true));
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
                ["nazev"] = v.Name, ["skupina"] = v.Group,
                ["stav"] = !v.Safe ? v.Private ? "soukrome, necte se" : "necte se kvuli bezpecnosti" : r?.Ability.ToString() ?? "Untried",
                ["hodnota"] = r?.Value is { } n ? Math.Round(n, 4) : null, ["jednotka"] = v.Unit, ["raw"] = r?.Raw,
            };
        }
        return new JsonObject { ["auto"] = car.Name, ["cas"] = at.ToString("yyyy-MM-dd'T'HH:mm:ss"), ["hodnoty"] = values };
    }

    public static Dictionary<string, Checked> FromJson(string json)
    {
        var found = new Dictionary<string, Checked>();
        if (JsonNode.Parse(json)?["hodnoty"] is not JsonObject values) return found;
        foreach (var (id, v) in values)
            if (Enum.TryParse<Ability>((string?)v?["stav"], out var ability) && ability != Ability.Untried)
                found[id] = new(ability, (double?)v!["hodnota"], (string?)v["raw"] ?? "");
        return found;
    }
}
