namespace ObdLogger;

/// <summary>How patiently to wait for a car.</summary>
/// <param name="Away">Between tries while the adapter is out of reach.</param>
/// <param name="Listen">How long to keep asking a car that is silent.</param>
/// <param name="Parked">The pause after that. The adapter in a parked car falls asleep only when it is left alone, and it saves the battery.</param>
public sealed record Patience(TimeSpan Away, TimeSpan Listen, TimeSpan Parked);

/// <summary>Waits until the car answers, so that nobody has to press Start.</summary>
/// <param name="pause">Waits for the given time, or shorter when something suggests that the owner has just got in.</param>
public sealed class CarWatch(Func<CancellationToken, Task<ILink>> connect, Func<Garage> garage, Patience patience, Func<TimeSpan, CancellationToken, Task> pause)
{
    /// <summary>What it is doing now: true while the adapter answers and the car does not.</summary>
    public bool AdapterAnswers { get; private set; }

    /// <param name="afterDrive">The last drive has just ended with the ignition still on, so only an engine that runs, or a car that went silent in between, begins another.</param>
    /// <returns>An open connection to a car that answers.</returns>
    public async Task<ILink> NextAsync(bool afterDrive, CancellationToken stop)
    {
        while (true)
        {
            ILink? link = null;
            var wait = patience.Away;
            try
            {
                link = await connect(stop);
                var elm = new ElmChannel(link);
                var cars = garage();
                await Adapter.SetUpAsync(elm, cars.Expected.Protocols[0], stop);
                AdapterAnswers = true;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(patience.Listen);
                try
                {
                    do await Adapter.WaitForCarAsync(elm, cars.Expected.Protocols, cars.OtherProtocols, null, limit.Token);
                    while (afterDrive && !await EngineStartsAsync(elm, limit.Token));
                    var ready = link;
                    link = null;
                    return ready;
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { wait = patience.Parked; }
            }
            catch (Exception e) when (e is LinkLostException or IOException or TimeoutException)
            {
                // Without the adapter nobody drives, so what comes next is another drive.
                afterDrive = false;
            }
            finally
            {
                AdapterAnswers = false;
                link?.Dispose();
            }
            await pause(wait, stop);
        }

        async Task<bool> EngineStartsAsync(ElmChannel elm, CancellationToken ct)
        {
            for (var silent = 0; silent < 2;)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                var reply = await Adapter.AskAsync(elm, "010C", ct);
                if (reply.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted.");
                if (reply.Status != ReplyStatus.Ok || reply.Payload.Length < 4) { silent++; continue; }
                silent = 0;
                if (reply.Payload[2] != 0 || reply.Payload[3] != 0) return true;
            }
            afterDrive = false;
            return false;
        }
    }
}
