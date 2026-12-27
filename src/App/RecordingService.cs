using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace ObdLogger.App;

/// <summary>Keeps recording with the screen off, until Stop.</summary>
[Service(ForegroundServiceType = ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation, Exported = false)]
public sealed class RecordingService : Service
{
    public const string StopAction = "stop";
    public const string SimulatedExtra = "simulated";
    public const string CheckExtra = "check";
    const string Channel = "zaznam";
    const string LastAdapter = "last_adapter";

    public static Progress? Latest { get; private set; }
    public static string Problem { get; private set; } = "";
    public static bool Running { get; private set; }

    /// <summary>The adapter being tried, for the screen.</summary>
    public static string Trying { get; private set; } = "";
    public static History? History { get; private set; }
    public static CheckProgress? Check { get; private set; }
    static Recording? recording;

    public static void Mark(DateTimeOffset when) => recording?.Mark(when);

    /// <summary>Name of the running recording, or null.</summary>
    public static string? Current => Running ? Latest?.Name : null;

    CancellationTokenSource? stop;
    PowerManager.WakeLock? awake;
    string adapterName = "", adapterAddress = "";
    int attempts;
    List<PairedDevice> nearby = [];

    public static ISharedPreferences Settings(Context c) => c.GetSharedPreferences("nastaveni", FileCreationMode.Private)!;
    public static void RememberAdapter(Context c, string address) => Settings(c).Edit()!.PutString(LastAdapter, address)!.Apply();

    public static List<PairedDevice> Paired(Context c)
    {
        var adapter = ((BluetoothManager)c.GetSystemService(BluetoothService)!).Adapter;
        return adapter?.BondedDevices?.Select(d => new PairedDevice(d.Name ?? "", d.Address!)).ToList() ?? [];
    }

    public static List<PairedDevice> Adapters(Context c) =>
        AdapterChoice.Candidates(Paired(c), Settings(c).GetString(LastAdapter, null));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == StopAction)
        {
            stop?.Cancel();
            if (!Running) StopSelf();
            return StartCommandResult.NotSticky;
        }
        if (Running) return StartCommandResult.NotSticky;

        Running = true;
        Latest = null;
        Check = null;
        Trying = "";
        var check = intent?.GetBooleanExtra(CheckExtra, false) ?? false;
        if (check) Check = new("Připojuji se k adaptéru", 0, 1, false);
        else History = null;
        Problem = "";
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(1, Notice(check),
            // Without it the place would stop coming once the screen is off.
            !check && PhonePlace.Allowed(this) ? ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation : ForegroundService.TypeConnectedDevice);
        else StartForeground(1, Notice(check));
        // A foreground service alone does not keep the processor awake.
        awake = ((PowerManager)GetSystemService(PowerService)!).NewWakeLock(WakeLockFlags.Partial, "daciaobd:zaznam");
        awake!.Acquire();
        stop = new CancellationTokenSource();
        _ = Task.Run(() => RunAsync(check, intent?.GetBooleanExtra(SimulatedExtra, false) ?? false, stop.Token));
        return StartCommandResult.NotSticky;
    }

    async Task RunAsync(bool check, bool simulated, CancellationToken ct)
    {
        PhonePlace? place = null;
        try
        {
            Func<CancellationToken, Task<ILink>> connect = ConnectAsync;
#if DEBUG
            if (simulated)
            {
                var car = SimulatedCar();
                adapterName = "napodobeny";
                connect = car.Connect;
            }
#endif
            if (check) { await CheckAsync(connect, ct); return; }
            place = new PhonePlace(this);
            recording = new Recording(connect, new Downloads(this), () => adapterName, c => PhoneWeather.FindAsync(this, c),
                CarStore.Garage(this), place: () => place.Last);
            History = recording.History;
            var met = false;
            recording.Changed += p =>
            {
                Latest = p;
                if (p.State != RecordingState.Checking) return;
                AdapterWorks();
                if (simulated || recording is not { Car: { } car } r || met) return;
                met = true;
                CarStore.Met(this, car, r.Print);
                CarStore.RememberDrive(this, p.Name, car);
            };
            try { await recording.RunAsync(ct); }
            finally { if (!simulated) KeepForCare(recording); }
        }
        catch (Exception e) { Problem = check ? $"Zjišťování skončilo chybou: {e.Message}" : $"Záznam skončil chybou: {e.Message}"; }
        finally
        {
            place?.Stop();
            Running = false;
            recording = null;
            awake?.Release();
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
        }
        try { await ServiceBook.CheckAsync(ApplicationContext!); } catch (Exception) { }
    }

    /// <summary>What the drive says about the car's upkeep.</summary>
    void KeepForCare(Recording done)
    {
        // Somebody else's car has no book here.
        if (done.Car is not { Foreign: false } car) return;
        try
        {
            ServiceBook.Change(ApplicationContext!, car, b =>
            {
                if (done.Mileage is { } km) b.SetMileage(ServiceBook.Today, km);
                b.StartVolts = done.Summary.LowestAtStart ?? b.StartVolts;
                if (car.Makers.Any(s => s.Name.StartsWith("vynechani_valec"))) b.Misfires = done.Summary.Total;
            });
        }
        catch (Exception e) { Problem = $"Údržbu se nepodařilo zapsat: {e.Message}"; }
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
        RememberAdapter(this, adapterAddress);
        adapterAddress = "";
        attempts = 0;
    }

#if DEBUG
    /// <summary>Made-up values that move, only for trying the screens.</summary>
    static Tests.FakeCar SimulatedCar()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[] Two(double v) => [(byte)((int)v >> 8), (byte)(int)v];
        return new Tests.FakeCar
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
#endif

    async Task<ILink> ConnectAsync(CancellationToken ct)
    {
        var bluetooth = ((BluetoothManager)GetSystemService(BluetoothService)!).Adapter;
        if (bluetooth?.IsEnabled != true) throw Trouble("Zapni Bluetooth.");
        var candidates = Adapters(this);
        if (candidates.Count == 0 && AdapterFinder.Needed) candidates = await FindAsync(bluetooth, ct);
        if (candidates.Count == 0) throw Trouble("Adaptér není v telefonu spárovaný.");

        // Each try moves on to the next device until one delivers data; that one is then first.
        var chosen = candidates[attempts++ % candidates.Count];
        Trying = attempts > candidates.Count ? $"{chosen.Name}, pokus {(attempts + candidates.Count - 1) / candidates.Count}" : chosen.Name;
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
            Problem = "Adaptér neodpovídá. Je zastrčený a není připojený v telefonu?";
            // Without the owner's phone settings at hand the reason itself has to be on the screen.
            if (AdapterFinder.Needed) Problem += $"\n{e.Message}";
            throw;
        }
    }

    /// <summary>The adapter found around when none is paired; kept until it fails.</summary>
    async Task<List<PairedDevice>> FindAsync(BluetoothAdapter bluetooth, CancellationToken ct)
    {
        if (nearby.Count > 0) return nearby;
        Trying = "Hledám adaptér v okolí";
        var around = await AdapterFinder.SearchAsync(this, bluetooth, ct);
        nearby = AdapterChoice.Candidates(around, Settings(this).GetString(LastAdapter, null));
        if (nearby.Count > 0) return nearby;
        throw Trouble(around.Count == 0 ? "V okolí nevidím žádné Bluetooth. Je adaptér zastrčený a zapnutá poloha?"
            : $"Adaptér v okolí nevidím. Vidím: {string.Join(", ", around.Select(d => d.Name))}.");
    }

    static LinkLostException Trouble(string text)
    {
        Problem = text;
        return new LinkLostException(text);
    }

    Notification Notice(bool check)
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        manager.CreateNotificationChannel(new NotificationChannel(Channel, "Probíhající záznam", NotificationImportance.Low));
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var end = PendingIntent.GetService(this, 1, new Intent(this, typeof(RecordingService)).SetAction(StopAction), PendingIntentFlags.Immutable);
        return new Notification.Builder(this, Channel)
            .SetContentTitle(check ? "Zjišťuji, co auto umí" : "Zapisuji data z auta")!.SetSmallIcon(Android.Resource.Drawable.StatNotifySync)!
            .SetContentIntent(open)!.SetOngoing(true)!
            .AddAction(new Notification.Action.Builder(null, "Stop", end).Build())!.Build()!;
    }
}
