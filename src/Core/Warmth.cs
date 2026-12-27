namespace ObdLogger;

/// <summary>
/// Whether the engine has reached its working temperature. The car tells the temperature of the coolant only; the oil follows
/// later, so its state is an estimate from the time driven with warm coolant.
/// </summary>
public sealed class Warmth
{
    /// <summary>Coolant of a warm engine; both cars settle a few degrees above it.</summary>
    public const double Warm = 80;
    const double Cold = 50, CooledDown = 60;
    /// <summary>The middle of the 10 to 20 minutes that owners measured the oil to need after the coolant.</summary>
    public static readonly TimeSpan OilDelay = TimeSpan.FromMinutes(15);

    double? coolant;
    TimeSpan running, warmFor;
    bool warm;

    /// <summary>How long the engine ran before it was warm; null when it never was.</summary>
    public TimeSpan? Took { get; private set; }
    public TimeSpan WarmFor => warmFor;

    public void Coolant(double value)
    {
        coolant = value;
        if (value >= Warm) { warm = true; Took ??= running; }
        else if (value < CooledDown) (warm, warmFor) = (false, TimeSpan.Zero);
    }

    public void Ran(TimeSpan time)
    {
        running += time;
        if (warm) warmFor += time;
    }

    /// <summary>The present state in a few words.</summary>
    public string? Now => coolant is not { } c ? null
        : !warm ? $"{(c < Cold ? "Motor je studený" : "Motor se zahřívá")}: {c:0} °C, zahřátý bude od {Warm:0} °C."
        : warmFor < OilDelay ? $"Motor je zahřátý. Olej se nejspíš prohřeje asi za {Math.Max(1, Math.Ceiling((OilDelay - warmFor).TotalMinutes)):0} min jízdy."
        : "Motor je zahřátý, nejspíš i olej.";

    /// <summary>The sentence for the summary of a drive.</summary>
    public string? Told(double? top) => top is not { } t ? null
        : Took is not { } took ? $"Motor se nezahřál: nejvíc měl {t:0} °C, zahřátý je od {Warm:0} °C."
        : (took < TimeSpan.FromMinutes(1) ? "Motor byl zahřátý už na začátku" : $"Motor se zahřál po {took.TotalMinutes:0} min")
          + $", nejvíc měl {t:0} °C. " + (warmFor < OilDelay ? "Olej se nejspíš prohřát nestihl." : "Nejspíš se prohřál i olej.");
}
