namespace ObdLogger;

/// <summary>The cars this device meets and what is known about recognizing them.</summary>
/// <param name="Expected">The one the owner chose or the last one that answered.</param>
/// <param name="Prints">Print of a car's control unit from an earlier meeting, by the car's id.</param>
/// <param name="ChoiceFor">What to record from a car.</param>
public sealed record Garage(IReadOnlyList<CarProfile> Cars, CarProfile Expected, IReadOnlyDictionary<string, string> Prints, Func<CarProfile, Choice> ChoiceFor)
{
    /// <summary>Codes and failed tests a car had at the end of its last drive; null when nobody has looked yet.</summary>
    public Func<CarProfile, IReadOnlyCollection<string>?> KnownTroubles { get; init; } = _ => null;
    public Func<CarProfile, VacuumHistory> Vacuum { get; init; } = _ => VacuumHistory.None;

    public static Garage Of(CarProfile car, Choice? choice = null) => new([car], car, new Dictionary<string, string>(), _ => choice ?? Choice.Nothing);

    /// <summary>Protocols of the other cars; an unknown one would hold everybody up with its search.</summary>
    public IReadOnlyList<string> OtherProtocols => [.. Cars.Where(c => !c.Foreign && !Expected.Foreign).SelectMany(c => c.Protocols).Distinct().Except(Expected.Protocols)];

    /// <summary>
    /// The way the unit talks and which common values it says it has. Neither changes on one car, and unlike
    /// its identification number they say nothing about the owner.
    /// </summary>
    public static string PrintOf(string protocol, ElmReply first) =>
        $"{(protocol is "3" or "4" or "5" ? "K" : protocol)}:{(first.Payload.Length >= 6 ? Convert.ToHexString(first.Payload.AsSpan(2, 4)) : "")}";

    /// <summary>Which car answered. A car met for the first time is told by its protocol; when two could be
    /// meant and none was expected, or the print belongs to none, it is the unknown one.</summary>
    public CarProfile Recognize(string protocol, string print)
    {
        if (Expected.Foreign) return Expected;
        if (Cars.FirstOrDefault(c => Prints.GetValueOrDefault(c.Id) == print) is { } met) return met;
        var possible = Cars.Where(c => !c.Foreign && !Prints.ContainsKey(c.Id) && c.Protocols.Contains(protocol)).ToList();
        if (possible.Contains(Expected)) return Expected;
        return possible.Count == 1 ? possible[0] : Cars.FirstOrDefault(c => c.Foreign) ?? Expected;
    }
}
