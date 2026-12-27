using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace ObdLogger.App;

/// <summary>Records with the screen off: one drive after Start, or every drive by itself while that is switched on.</summary>
[Service(ForegroundServiceType = ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation, Exported = false)]
public sealed class RecordingService : Service
{
    public const string StopAction = "stop";
    public const string SimulatedExtra = "simulated";
    public const string CheckExtra = "check";
    const string Channel = "recording";
    public const string LastAdapter = "last_adapter", LastName = "last_adapter_name";

    public static Progress? Latest { get; private set; }
    public static string Problem { get; private set; } = "";
    public static bool Running { get; private set; }

    /// <summary>The adapter being tried, for the screen.</summary>
    public static string Trying { get; private set; } = "";
    public static History? History { get; private set; }
    public static CheckProgress? Check { get; private set; }
    static Recording? recording;

    /// <summary>It waits for the car by itself. Only a drive or a check counts as running.</summary>
    public static bool Waiting { get; private set; }
    public static bool AdapterAnswers => watch?.AdapterAnswers == true;
    static CarWatch? watch;
    const string AutoSetting = "automatic", OffAction = "turn_off", WakeAction = "wake";

    /// <summary>A car radio lives in the car and has power only when somebody drives. A phone would fight it for the adapter, so there the owner has to switch it on.</summary>
    public static bool Auto(Context c) => Settings(c).GetBoolean(AutoSetting, AdapterFinder.Needed);

    public static void SetAuto(Context c, bool on)
    {
        Settings(c).Edit()!.PutBoolean(AutoSetting, on)!.Apply();
        if (on) StartAuto(c); else if (Waiting || Running) c.StartService(new Intent(c, typeof(RecordingService)).SetAction(OffAction));
    }

    /// <summary>Quietly does nothing when it is switched off or not yet allowed.</summary>
    public static void StartAuto(Context c)
    {
        if (!Auto(c) || !MainActivity.MayRecord(c)) return;
        try { c.StartForegroundService(new Intent(c, typeof(RecordingService)).SetAction(WakeAction)); }
        catch (Exception e) { Problem = Say.With($"Automatic recording cannot be started: {e.Message}"); }
    }

    static Patience Patience => AdapterFinder.Needed
        ? new(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1))
        // The phone may lie all night within reach of the parked car.
        : new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(45));

    sealed record Order(bool Check, bool Simulated);
    Order? order;
    CancellationTokenSource? loop, waiting;
    TaskCompletionSource nudge = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Nudges? nudges;
    Speaker? speaker;

    public static void Mark(DateTimeOffset when) => recording?.Mark(when);

    /// <summary>Name of the running recording, or null.</summary>
    public static string? Current => Running ? Latest?.Name : null;

    CancellationTokenSource? stop;
    PowerManager.WakeLock? awake;
    string adapterName = "", adapterAddress = "";
    int attempts;
    List<PairedDevice> nearby = [];

    const string SettingsName = "settings";
    static readonly Lock taking = new();
    static bool taken;

    public static ISharedPreferences Settings(Context c)
    {
        var settings = c.GetSharedPreferences(SettingsName, FileCreationMode.Private)!;
        lock (taking)
        {
            if (!taken && settings.All!.Count == 0)
                foreach (var former in Former.Names(SettingsName)) Take(c.GetSharedPreferences(former, FileCreationMode.Private)!, settings);
            taken = true;
        }
        return settings;
    }

    /// <summary>Settings saved under former names; they stay where they are too.</summary>
    static void Take(ISharedPreferences former, ISharedPreferences settings)
    {
        var edit = settings.Edit()!;
        foreach (var (key, value) in former.All!)
            // The visible copy of the service book gets a new file under the present name.
            if (key.StartsWith("care_copy")) continue;
            else if (value is bool or Java.Lang.Boolean) edit.PutBoolean(Former.Of(key), former.GetBoolean(key, false));
            else { var (now, text) = Former.Setting(key, former.GetString(key, null)); edit.PutString(now, text); }
        edit.Commit();
    }

    /// <summary>A channel the device already has keeps the sound the owner gave it, so its former name stays.</summary>
    public static string ChannelId(NotificationManager manager, string name) => Former.Names(name).FirstOrDefault(n => manager.GetNotificationChannel(n) is not null) ?? name;
    public static void RememberAdapter(Context c, string address, string name) =>
        Settings(c).Edit()!.PutString(LastAdapter, address)!.PutString(LastName, name)!.Apply();

    static RecordingService? running;
    static TaskCompletionSource? held;

    /// <summary>Keeps the waiting away from Bluetooth until disposed.</summary>
    public static async Task<IDisposable> HoldAsync()
    {
        var mine = held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        running?.waiting?.Cancel();
        for (var i = 0; i < 150 && Waiting; i++) await Task.Delay(100);
        return new Release(mine);
    }

    sealed class Release(TaskCompletionSource mine) : IDisposable
    {
        public void Dispose() { if (held == mine) held = null; mine.TrySetResult(); }
    }

    public static List<PairedDevice> Paired(Context c)
    {
        var adapter = ((BluetoothManager)c.GetSystemService(BluetoothService)!).Adapter;
        return adapter?.BondedDevices?.Select(d => new PairedDevice(d.Name ?? "", d.Address!)).ToList() ?? [];
    }

    public static List<PairedDevice> Adapters(Context c) =>
        AdapterChoice.Candidates(Known(c), Settings(c).GetString(LastAdapter, null));

    /// <summary>An adapter that worked without pairing is not among the paired ones.</summary>
    static IEnumerable<PairedDevice> Known(Context c)
    {
        var paired = Paired(c);
        return Settings(c).GetString(LastAdapter, null) is { } last && Settings(c).GetString(LastName, null) is { } name && paired.All(p => p.Address != last)
            ? paired.Prepend(new(name, last)) : paired;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        switch (intent?.Action)
        {
            case StopAction:
                stop?.Cancel();
                if (loop is null) StopSelf();
                return StartCommandResult.NotSticky;
            case OffAction:
                waiting?.Cancel();
                if (loop is null) StopSelf();
                return StartCommandResult.NotSticky;
        }
        // Every start of this kind has to be answered by a notification, a repeated one too.
        Show();
        if (intent?.Action is null && intent is not null)
        {
            if (Running) return Sticky();
            order = new(intent.GetBooleanExtra(CheckExtra, false), intent.GetBooleanExtra(SimulatedExtra, false));
            // From here on the screen shows the new work, even before the waiting has ended.
            Begin(order.Check);
            waiting?.Cancel();
        }
        else Hurry();
        if (loop is null)
        {
            loop = new();
            _ = Task.Run(LoopAsync);
        }
        return Sticky();
    }

    StartCommandResult Sticky() => Auto(this) ? StartCommandResult.Sticky : StartCommandResult.NotSticky;

    /// <summary>Tries the car now instead of after the pause.</summary>
    void Hurry()
    {
        StayAwake(true);
        nudge.TrySetResult();
    }

    /// <summary>A foreground service alone does not keep the processor awake.</summary>
    void StayAwake(bool yes)
    {
        if (awake is null)
        {
            awake = ((PowerManager)GetSystemService(PowerService)!).NewWakeLock(WakeLockFlags.Partial, "obdlogger:recording")!;
            awake.SetReferenceCounted(false);
        }
        if (yes) awake.Acquire(); else awake.Release();
    }

    static void Begin(bool check)
    {
        Running = true;
        Latest = null;
        Trying = Problem = "";
        Check = check ? new(Say.It("Connecting to the adapter"), 0, 1, false) : null;
        if (!check) History = null;
    }

    async Task LoopAsync()
    {
        StayAwake(true);
        running = this;
        var afterDrive = false;
        using var copying = new CancellationTokenSource();
        var copy = CopyAsync(copying.Token);
        try
        {
            while (true)
            {
                if (order is { } o)
                {
                    order = null;
                    await RunAsync(o.Check, o.Simulated, null);
                    afterDrive = !o.Check;
                    continue;
                }
                if (!Auto(this)) return;
                if (held is { } wait) { await wait.Task; continue; }
                ILink? link;
                using (waiting = new())
                {
                    nudges ??= new(this, Hurry);
                    Waiting = true;
                    Show();
                    try { link = await (watch = new CarWatch(ConnectAsync, () => CarStore.Garage(this), Patience, PauseAsync)).NextAsync(afterDrive, waiting.Token); }
                    catch (System.OperationCanceledException) { continue; }
                    finally
                    {
                        (Waiting, watch, waiting) = (false, null, null);
                        StayAwake(true);
                    }
                }
                if (order is not null) { link.Dispose(); continue; }
                Begin(false);
                await RunAsync(false, false, link);
                afterDrive = true;
            }
        }
        catch (Exception e) { Problem = Say.With($"Automatic recording ended with an error: {e.Message}"); }
        finally
        {
            running = null;
            copying.Cancel();
            await copy;
            nudges?.Dispose();
            nudges = null;
            speaker?.Dispose();
            speaker = null;
            loop = null;
            StayAwake(false);
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
        }
    }

    /// <summary>Follows the recording on the flash drive, because the power of a car radio ends without a warning.</summary>
    async Task CopyAsync(CancellationToken ct)
    {
        var (last, complete, tried) = ((string?)null, false, DateTime.MinValue);
        try
        {
            while (true)
            {
                var now = Current;
                if (now is not null) await Flash.CopyAsync(this, now);
                else if (last is not null || !complete && DateTime.UtcNow - tried > TimeSpan.FromMinutes(1))
                {
                    tried = DateTime.UtcNow;
                    complete = await Flash.CopyAsync(this);
                }
                last = now;
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
        }
        catch (System.OperationCanceledException) { await Flash.CopyAsync(this); }
    }

    /// <summary>The processor may sleep meanwhile; an alarm or a nudge wakes it.</summary>
    async Task PauseAsync(TimeSpan time, CancellationToken ct)
    {
        var early = nudge = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var alarms = (AlarmManager)GetSystemService(AlarmService)!;
        var ring = PendingIntent.GetService(this, 2, new Intent(this, typeof(RecordingService)).SetAction(WakeAction), PendingIntentFlags.Immutable)!;
        if (time > TimeSpan.FromSeconds(30))
        {
            alarms.SetAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, SystemClock.ElapsedRealtime() + (long)time.TotalMilliseconds, ring);
            StayAwake(false);
            // The alarm may come late, the timer only while something else keeps the processor awake.
            await Task.WhenAny(early.Task, Task.Delay(time, ct));
        }
        else await Task.WhenAny(early.Task, Task.Delay(time, ct));
        alarms.Cancel(ring);
        StayAwake(true);
        ct.ThrowIfCancellationRequested();
    }

    /// <param name="ready">Already connected by the waiting.</param>
    async Task RunAsync(bool check, bool simulated, ILink? ready)
    {
        using var ending = stop = new();
        var ct = ending.Token;
        PhonePlace? place = null;
        PhoneSensors? sensors = null;
        try
        {
            Show();
            // A drive that began by itself also ends by itself, soon after the engine.
            var byItself = ready is not null;
            Func<CancellationToken, Task<ILink>> connect = c =>
            {
                if (Interlocked.Exchange(ref ready, null) is { } first) return Task.FromResult(first);
                return ConnectAsync(c);
            };
#if DEBUG
            if (simulated)
            {
                var car = Tests.FakeCar.Moving();
                adapterName = "simulated";
                connect = car.Connect;
            }
#endif
            if (check) { await CheckAsync(connect, ct); return; }
            place = new PhonePlace(this);
            var drive = recording = new Recording(connect, new Downloads(this), () => adapterName, c => PhoneWeather.FindAsync(this, c),
                CarStore.Garage(this), byItself ? TimeSpan.FromMinutes(2) : null, () => place.Last);
            History = drive.History;
            place.Tell = (signal, value, unit, raw) => drive.Outside(signal, value, unit, raw);
            sensors = new PhoneSensors(this, (signal, value, unit, raw) => drive.Outside(signal, value, unit, raw));
            drive.Summary.Alerts.Raised += Warn;
            var met = false;
            drive.Changed += p =>
            {
                Latest = p;
                if (p.State != RecordingState.Checking) return;
                AdapterWorks();
                if (simulated || drive.Car is not { } car || met) return;
                met = true;
                CarStore.Met(this, car, drive.Print);
                CarStore.RememberDrive(this, p.Name, car);
            };
            try { await drive.RunAsync(ct); }
            finally { if (!simulated) KeepForCare(drive); }
        }
        catch (Exception e) { Problem = check ? Say.With($"The check ended with an error: {e.Message}") : Say.With($"The recording ended with an error: {e.Message}"); }
        finally
        {
            ready?.Dispose();
            place?.Stop();
            sensors?.Stop();
            stop = null;
            recording = null;
            Running = order is not null;
        }
        try { await ServiceBook.CheckAsync(ApplicationContext!); } catch (Exception) { }
    }

    /// <summary>Says it aloud and leaves it among the notifications.</summary>
    void Warn(Alert alert)
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        var channel = ChannelId(manager, "strange");
        manager.CreateNotificationChannel(new NotificationChannel(channel, Say.It("The car behaves strangely"), NotificationImportance.High));
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        manager.Notify(100 + (alert.Id.GetHashCode() & 0xFFFF), new Notification.Builder(this, channel).SetContentTitle(alert.Title)!.SetContentText(alert.Text)!
            .SetStyle(new Notification.BigTextStyle().BigText(alert.Text))!.SetSmallIcon(Android.Resource.Drawable.StatSysWarning)!
            .SetContentIntent(open)!.SetAutoCancel(true)!.Build());
        (speaker ??= new Speaker(this)).Tell(alert.Title);
    }

    /// <summary>What the drive says about the car's upkeep.</summary>
    void KeepForCare(Recording done)
    {
        if (done.Car is { } any && done.Summary.Alerts is { WasRead: true, Lasting: var troubles }) CarStore.RememberTroubles(this, any, troubles);
        if (done.Car is { } measured) CarStore.RememberVacuum(this, measured, done.Summary);
        // Somebody else's car has no book here.
        if (done.Car is not { Foreign: false } car) return;
        try
        {
            ServiceBook.Change(ApplicationContext!, car, b =>
            {
                if (done.Mileage is { } km) b.SetMileage(ServiceBook.Today, km);
                b.StartVolts = done.Summary.LowestAtStart ?? b.StartVolts;
                if (car.Makers.Any(s => s.Name.StartsWith("misfires_cylinder"))) b.Misfires = done.Summary.Total;
            });
        }
        catch (Exception e) { Problem = Say.With($"The service book could not be written: {e.Message}"); }
    }

    async Task CheckAsync(Func<CancellationToken, Task<ILink>> connect, CancellationToken ct)
    {
        var found = new CarCheck(connect, CarStore.Garage(this));
        found.Changed += p =>
        {
            Check = p;
            if (p.Done > 0) AdapterWorks();
        };
        try { await found.RunAsync(ct); }
        catch (System.OperationCanceledException) { }
        finally
        {
            if (found.Car is { } car && found.Results.Count > 0)
            {
                CarStore.Met(this, car, found.Print);
                ValueStore.Save(this, car, found.Results);
            }
        }
    }

    void AdapterWorks()
    {
        Problem = "";
        if (adapterAddress == "") return;
        RememberAdapter(this, adapterAddress, adapterName);
        adapterAddress = "";
        attempts = 0;
    }

    async Task<ILink> ConnectAsync(CancellationToken ct)
    {
        var bluetooth = ((BluetoothManager)GetSystemService(BluetoothService)!).Adapter;
        if (bluetooth is null || !bluetooth.IsEnabled && !Settings(this).GetBoolean("simulate", false)) throw Trouble(Say.It("Switch Bluetooth on."));
#if DEBUG
        // To try the recording without Start on a device without a car: half a minute of driving, half a minute of standing.
        if (Settings(this).GetBoolean("simulate", false))
        {
            var now = SystemClock.ElapsedRealtime() / 30_000 % 2 == 0;
            if (!now) throw Trouble(Say.It("The simulated car is standing."));
            var car = Tests.FakeCar.Moving();
            var live = car.Live;
            car.Live = c => c == "0105" ? [160] : live?.Invoke(c);
            _ = Task.Delay(30_000).ContinueWith(_ => car.OnFast = _ => Tests.FakeCar.Trouble.Unplugged);
            return await car.Connect(ct);
        }
#endif
        var candidates = Adapters(this);
        // A paired adapter that is no longer in the car must not hide the new one.
        var missed = candidates.Count > 0 && attempts >= candidates.Count && attempts % (candidates.Count + 1) == candidates.Count;
        if (missed) attempts++;
        if (AdapterFinder.Needed && (candidates.Count == 0 || missed)) candidates = await FindAsync(bluetooth, ct);
        if (candidates.Count == 0) throw Trouble(Say.It("No adapter is known yet. Tap Adapter at the top."));

        // Each try moves on to the next device until one delivers data; that one is then first.
        var chosen = candidates[attempts++ % candidates.Count];
        Trying = attempts > candidates.Count ? Say.With($"{chosen.Name}, try {(attempts + candidates.Count - 1) / candidates.Count}") : chosen.Name;
        try
        {
            var link = await BluetoothLinks.OpenAsync(this, bluetooth.GetRemoteDevice(chosen.Address)!, ct);
            adapterName = chosen.Name;
            adapterAddress = chosen.Address;
            return link;
        }
        catch (LinkLostException e)
        {
            nearby = [];
            Problem = Say.It("The adapter does not answer. Is it plugged in and not connected to a phone?");
            // Without the owner's phone settings at hand the reason itself has to be on the screen.
            if (AdapterFinder.Needed) Problem += $"\n{e.Message}";
            throw;
        }
    }

    /// <summary>The adapter found around when none is paired; kept until it fails.</summary>
    async Task<List<PairedDevice>> FindAsync(BluetoothAdapter bluetooth, CancellationToken ct)
    {
        if (nearby.Count > 0) return nearby;
        Trying = Say.It("Looking for an adapter nearby");
        var around = await AdapterFinder.SearchAsync(this, bluetooth, ct);
        nearby = AdapterChoice.Candidates(around, Settings(this).GetString(LastAdapter, null));
        if (nearby.Count > 0) return nearby;
        throw Trouble(around.Count == 0 ? Say.It("No Bluetooth device is within reach. Is the adapter plugged in and location switched on?")
            : Say.With($"No adapter is within reach. Visible: {string.Join(", ", around.Select(d => d.Name))}."));
    }

    static LinkLostException Trouble(string text)
    {
        Problem = text;
        return new LinkLostException(text);
    }

    void Show()
    {
        var notice = Notice();
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) { StartForeground(1, notice); return; }
        var kind = ForegroundService.TypeConnectedDevice;
        // Without it the place would stop coming once the screen is off. Started from the background it may be refused.
        if (PhonePlace.Allowed(this))
            try { StartForeground(1, notice, kind | ForegroundService.TypeLocation); return; }
            catch (Exception) { }
        StartForeground(1, notice, kind);
    }

    Notification Notice()
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        var channel = ChannelId(manager, Channel);
        manager.CreateNotificationChannel(new NotificationChannel(channel, Say.It("Recording in progress"), NotificationImportance.Low));
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var builder = new Notification.Builder(this, channel)
            .SetContentTitle(!Running ? Say.It("Waiting for the car") : Check is not null ? Say.It("Finding out what the car can do") : Say.It("Recording data from the car"))!.SetSmallIcon(Android.Resource.Drawable.StatNotifySync)!
            .SetContentIntent(open)!.SetOngoing(true)!;
        if (!Running) return builder.SetContentText(Say.It("The drive will be recorded by itself."))!.Build()!;
        var end = PendingIntent.GetService(this, 1, new Intent(this, typeof(RecordingService)).SetAction(StopAction), PendingIntentFlags.Immutable);
        return builder.AddAction(new Notification.Action.Builder(null, "Stop", end).Build())!.Build()!;
    }
}
