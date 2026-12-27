using System.Text.Json.Nodes;

namespace ObdLogger.Desktop;

/// <summary>The recording or the check that runs now. It works in the background; the window only looks at it.</summary>
sealed class Session(Library library)
{
    const string LastAdapter = "last_adapter";
    CancellationTokenSource? stop;
    Recording? recording;
    string adapterName = "", adapterAddress = "";
    int attempts;

    public Progress? Latest { get; private set; }
    public CheckProgress? Check { get; private set; }
    public History? History { get; private set; }
    public string Problem { get; private set; } = "";
    public string Trying { get; private set; } = "";
    public bool Running { get; private set; }
    public bool Checking => Running && Check is not null;
    /// <summary>Name of the running recording, or null.</summary>
    public string? Current => Running && !Checking ? Latest?.Name : null;

    public void RememberAdapter(string address) => library[LastAdapter] = address;
    public List<PairedDevice> Adapters() => AdapterChoice.Candidates(Bluetooth.Paired(), library[LastAdapter]);
    public void Mark(DateTimeOffset when) => recording?.Mark(when);
    public void Stop() => stop?.Cancel();

    public void Start(bool check, Func<CancellationToken, Task<ILink>>? simulated = null)
    {
        if (Running) return;
        (Running, Latest, Problem, Trying, attempts) = (true, null, "", "", 0);
        Check = check ? new(Say.It("Connecting to the adapter"), 0, 1, false) : null;
        if (!check) History = null;
        stop = new();
        var ct = stop.Token;
        if (simulated is not null) adapterName = "simulated";
        _ = Task.Run(() => RunAsync(check, simulated ?? ConnectAsync, ct));
    }

    async Task RunAsync(bool check, Func<CancellationToken, Task<ILink>> connect, CancellationToken ct)
    {
        try { if (check) await CheckAsync(connect, ct); else await RecordAsync(connect, ct); }
        catch (Exception e) { Problem = check ? Say.With($"The check ended with an error: {e.Message}") : Say.With($"The recording ended with an error: {e.Message}"); }
        finally { recording = null; Running = false; }
    }

    async Task RecordAsync(Func<CancellationToken, Task<ILink>> connect, CancellationToken ct)
    {
        // A computer does not know where it is, so there is neither a place nor the weather.
        var r = recording = new Recording(connect, library, () => adapterName, _ => Task.FromResult(new JsonObject { ["state"] = "not looked for on a computer" }), library.Garage());
        History = r.History;
        var met = false;
        r.Changed += p =>
        {
            Latest = p;
            if (p.State != RecordingState.Checking) return;
            AdapterWorks();
            if (r.Car is not { } car || met) return;
            met = true;
            library.Met(car, r.Print);
            library.RememberDrive(p.Name, car.Name);
        };
        try { await r.RunAsync(ct); }
        finally
        {
            if (r.Car is { } any && r.Summary.Alerts is { WasRead: true, Lasting: var troubles }) library.RememberTroubles(any, troubles);
            if (r.Car is { } measured) library.RememberVacuum(measured, r.Summary);
            // Somebody else's car has no book here.
            if (r.Car is { Foreign: false } car)
                library.Change(car, b =>
                {
                    if (r.Mileage is { } km) b.SetMileage(Library.Today, km);
                    b.StartVolts = r.Summary.LowestAtStart ?? b.StartVolts;
                    if (car.Makers.Any(s => s.Name.StartsWith("misfires_cylinder"))) b.Misfires = r.Summary.Total;
                });
        }
    }

    async Task CheckAsync(Func<CancellationToken, Task<ILink>> connect, CancellationToken ct)
    {
        var found = new CarCheck(connect, library.Garage());
        found.Changed += p =>
        {
            Check = p;
            if (p.Done > 0) AdapterWorks();
        };
        try { await found.RunAsync(ct); }
        catch (OperationCanceledException) { }
        finally
        {
            if (found.Car is { } car && found.Results.Count > 0)
            {
                library.Met(car, found.Print);
                library.SaveResults(car, found.Results);
            }
        }
    }

    void AdapterWorks()
    {
        Problem = "";
        if (adapterAddress == "") return;
        RememberAdapter(adapterAddress);
        (adapterAddress, attempts) = ("", 0);
    }

    async Task<ILink> ConnectAsync(CancellationToken ct)
    {
        if (!Bluetooth.IsOn) throw Trouble(Say.It("Bluetooth is off, or this computer does not have it."));
        var candidates = Adapters();
        if (candidates.Count == 0) throw Trouble(Say.It("The adapter is not paired in Windows."));

        // Each try moves on to the next device until one delivers data; that one is then first.
        var chosen = candidates[attempts++ % candidates.Count];
        Trying = attempts > candidates.Count ? Say.With($"{chosen.Name}, try {(attempts + candidates.Count - 1) / candidates.Count}") : chosen.Name;
        try
        {
            var link = await Bluetooth.OpenAsync(chosen, ct);
            (adapterName, adapterAddress) = (chosen.Name, chosen.Address);
            return link;
        }
        catch (LinkLostException e)
        {
            Problem = Say.With($"The adapter does not answer. Is it plugged in and not connected to the phone or radio?\n{e.Message}");
            throw;
        }
    }

    LinkLostException Trouble(string text)
    {
        Problem = text;
        return new LinkLostException(text);
    }
}
