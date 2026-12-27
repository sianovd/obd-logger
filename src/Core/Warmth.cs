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
        : !warm ? Say.With($"{(c < Cold ? Say.It("The engine is cold") : Say.It("The engine is warming up"))}: {c:0} °C, warm is from {Warm:0} °C.")
        : warmFor < OilDelay ? Say.With($"The engine is warm. The oil will probably be warm after about {Math.Max(1, Math.Ceiling((OilDelay - warmFor).TotalMinutes)):0} min of driving.")
        : Say.It("The engine is warm, probably the oil too.");

    /// <summary>The sentence for the summary of a drive.</summary>
    public string? Told(double? top) => top is not { } t ? null
        : Took is not { } took ? Say.With($"The engine did not warm up: {t:0} °C at most, warm is from {Warm:0} °C.")
        : (took < TimeSpan.FromMinutes(1) ? Say.It("The engine was warm from the beginning") : Say.With($"The engine warmed up after {took.TotalMinutes:0} min"))
          + Say.With($", {t:0} °C at most. ") + (warmFor < OilDelay ? Say.It("The oil probably did not get warm.") : Say.It("The oil probably got warm too."));
}
