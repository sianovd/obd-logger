using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Five tabs: the drive, its charts, the table of values, the upkeep and the saved recordings.</summary>
[Activity(MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, ScreenOrientation = ScreenOrientation.Nosensor)]
public sealed class MainActivity : Activity
{
    static string[] Names => [Say.It("Drive"), Say.It("Charts"), Say.It("Values"), Say.It("Upkeep"), Say.It("Recordings")];

    readonly Handler timer = new(Looper.MainLooper!);
    readonly TextView[] tabs = new TextView[Names.Length];
    IPage[] pages = null!;
    DrivePage drive = null!;
    RecordingsPage recordings = null!;
    CarePage care = null!;
    AdapterPage adapters = null!;
    const int Care = 3, Adapters = 5;
    FrameLayout place = null!;
    int shown;
    bool wasRunning, visible;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        drive = new DrivePage(this);
        recordings = new RecordingsPage(this);
        care = new CarePage(this);
        adapters = new AdapterPage(this);
        pages = [drive, new ChartsPage(this), new ValuesPage(this), care, recordings, adapters];

        var root = Ui.Column(this);
        root.SetFitsSystemWindows(true);
        root.SetBackgroundColor(Ui.Page);
        place = new FrameLayout(this);
        root.AddView(place, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        var bar = new LinearLayout(this);
        bar.SetBackgroundColor(Ui.Card);
        for (var i = 0; i < Names.Length; i++)
        {
            var at = i;
            var tab = new TextView(this) { Text = Names[i], TextSize = 14, Gravity = GravityFlags.Center, Clickable = true, Focusable = true };
            tab.Click += (_, _) => Open(at);
            bar.AddView(tab, new LinearLayout.LayoutParams(0, this.Dp(60), 1));
            tabs[i] = tab;
        }
        root.AddView(bar);
        SetContentView(root);
        Window!.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        Open(state?.GetInt("tab") ?? (Notified(Intent!) ? Care : 0));
        ServiceBook.Schedule(ApplicationContext!);
#if DEBUG
        if (state is null && Intent!.GetBooleanExtra(RecordingService.SimulatedExtra, false)) Start(true, Intent!.GetBooleanExtra(RecordingService.CheckExtra, false));
#endif
    }

    protected override void OnSaveInstanceState(Bundle state)
    {
        base.OnSaveInstanceState(state);
        state.PutInt("tab", shown);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent is not null && Notified(intent)) Open(Care);
    }

    /// <summary>A notification belongs to one car, so that one is shown.</summary>
    bool Notified(Intent intent)
    {
        if (Profiles.Find(intent.GetStringExtra(ServiceBook.OpenExtra)) is not { } car) return false;
        if (car != CarStore.Current(this) && !RecordingService.Running) { CarStore.Show(this, car); CarChanged(); }
        return true;
    }

    /// <summary>Another car is shown from now on.</summary>
    public void CarChanged()
    {
        care.Leave();
        pages[shown].Reload();
        MarkCare();
    }

    /// <summary>The tab shows how many things wait to be done now.</summary>
    public void MarkCare()
    {
        try
        {
            var car = CarStore.Current(this);
            var due = car.Foreign ? 0 : ServiceBook.Read(ApplicationContext!, car, b => b.States(ServiceBook.Today).Count(s => s.Need == Need.Now));
            tabs[Care].Text = due == 0 ? Names[Care] : $"{Names[Care]} {due}";
        }
        catch (Exception e) { Message(Say.With($"The service book cannot be read: {e.Message}")); }
    }

    void Open(int page)
    {
        if (page != Adapters) adapters.Leave();
        shown = page;
        place.RemoveAllViews();
        place.AddView(pages[page].View);
        for (var i = 0; i < tabs.Length; i++)
        {
            tabs[i].SetTextColor(i == page ? Color.White : Ui.Soft);
            tabs[i].SetTypeface(null, i == page ? TypefaceStyle.Bold : TypefaceStyle.Normal);
            tabs[i].SetBackgroundColor(i == page ? Ui.Raised : Ui.Card);
            tabs[i].Selected = i == page;
        }
        pages[page].Reload();
        pages[page].Refresh();
    }

    public override void OnBackPressed()
    {
        if (pages[shown] == recordings && recordings.Back() || pages[shown] == care && care.Back()) return;
        if (shown != 0) Open(0); else base.OnBackPressed();
    }

    protected override void OnResume()
    {
        base.OnResume();
        visible = true;
        Changed();
        MarkCare();
        // Opened by the owner it may follow the place too, which it may not after the device was switched on.
        if (RecordingService.Auto(this))
            if (Allowed) RecordingService.StartAuto(this);
            else if (!RecordingService.Settings(this).GetBoolean("asked_auto", false))
            {
                RecordingService.Settings(this).Edit()!.PutBoolean("asked_auto", true)!.Apply();
                SwitchAuto(true);
            }
        if (RecordingService.Running) return;
        _ = Flash.CopyAsync(ApplicationContext!);
        _ = Task.Run(async () => { try { await new Downloads(ApplicationContext!).CompleteWeatherAsync(); } catch (Exception) { } });
        _ = Task.Run(async () => { try { await ServiceBook.CheckAsync(ApplicationContext!); } catch (Exception) { } });
    }

    protected override void OnPause()
    {
        base.OnPause();
        visible = false;
        timer.RemoveCallbacksAndMessages(null);
    }

    void Changed()
    {
        wasRunning = RecordingService.Running;
        // Someone may be watching the numbers, so the screen does not go dark meanwhile.
        if (wasRunning) Window!.AddFlags(WindowManagerFlags.KeepScreenOn); else Window!.ClearFlags(WindowManagerFlags.KeepScreenOn);
        pages[shown].Reload();
        MarkCare();
        Refresh();
    }

    void Refresh()
    {
        if (!visible) return;
        if (wasRunning != RecordingService.Running) { Changed(); return; }
        pages[shown].Refresh();
        timer.RemoveCallbacksAndMessages(null);
        timer.PostDelayed(Refresh, 300);
    }

    /// <summary>What a recording cannot do without: Bluetooth since Android 12, the shared folder up to Android 9.</summary>
    static string[] Needed => OperatingSystem.IsAndroidVersionAtLeast(31) ? [Android.Manifest.Permission.BluetoothConnect]
        // Before Android 12 the place is what allows a search for Bluetooth devices.
        : OperatingSystem.IsAndroidVersionAtLeast(29) ? [Android.Manifest.Permission.AccessFineLocation]
        : [Android.Manifest.Permission.WriteExternalStorage, Android.Manifest.Permission.AccessCoarseLocation];

    public static bool MayRecord(Context c) => Needed.All(p => c.CheckSelfPermission(p) == Permission.Granted);
    bool Allowed => MayRecord(this);

    /// <summary>Switches the recording without Start on or off; what it needs is asked for first.</summary>
    public void SwitchAuto(bool on)
    {
        if (on && !Allowed)
        {
            RequestPermissions([Android.Manifest.Permission.AccessFineLocation, Android.Manifest.Permission.AccessCoarseLocation, .. Needed,
                .. OperatingSystem.IsAndroidVersionAtLeast(33) ? [Android.Manifest.Permission.PostNotifications] : Array.Empty<string>()], 4);
            return;
        }
        RecordingService.SetAuto(this, on);
        drive.Refresh();
    }

    public void Start(bool simulated, bool check = false)
    {
        var wanted = new List<string> { Android.Manifest.Permission.AccessCoarseLocation, Android.Manifest.Permission.AccessFineLocation };
        wanted.AddRange(Needed.Except(wanted));
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) wanted.Add(Android.Manifest.Permission.PostNotifications);
        var missing = wanted.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        // Everything is asked for once; later only what a recording needs can hold it back.
        var asked = RecordingService.Settings(this).GetBoolean("asked_route", false);
        if (missing.Length > 0 && (!asked || !Allowed))
        {
            RecordingService.Settings(this).Edit()!.PutBoolean("asked_route", true)!.Apply();
            RequestPermissions(missing, (simulated ? 2 : 1) + (check ? 10 : 0));
            return;
        }
        if (!simulated && !AdapterFinder.Needed && RecordingService.Adapters(this).Count == 0) { Open(Adapters); return; }
        StartForegroundService(new Intent(this, typeof(RecordingService)).PutExtra(RecordingService.SimulatedExtra, simulated)
            .PutExtra(RecordingService.CheckExtra, check));
        Changed();
    }

    public void SaveNote()
    {
        // The exact place is asked for only here; without it the note is saved all the same.
        if (CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) != Permission.Granted
            && !RecordingService.Settings(this).GetBoolean("asked_place", false))
        {
            RecordingService.Settings(this).Edit()!.PutBoolean("asked_place", true)!.Apply();
            RequestPermissions([Android.Manifest.Permission.AccessFineLocation, Android.Manifest.Permission.AccessCoarseLocation, .. Needed], 3);
            return;
        }
        var saved = DateTimeOffset.Now;
        var recording = RecordingService.Current;
        var content = OwnerNote.Create(drive.NoteText, drive.TypingFrom ?? saved, saved, recording, RecordingService.Latest);
        var name = OwnerNote.FileName(recording, saved.LocalDateTime);
        var files = new Downloads(ApplicationContext!);
        try { files.WriteInfo(name, Json(content)); }
        catch (Exception e) { Message(Say.With($"The note could not be saved: {e.Message}")); return; }
        RecordingService.Mark(drive.TypingFrom ?? saved);
        drive.ClearNote();
        Toast.MakeText(this, Say.It("Note saved"), ToastLength.Short)!.Show();
        // The text is safe by now; the place and the weather are added when they are known.
        var context = ApplicationContext!;
        _ = Task.Run(async () =>
        {
            try { await PhoneWeather.DescribeAsync(context, content); files.WriteInfo(name, Json(content)); }
            catch (Exception) { }
        });
    }

    static string Json(System.Text.Json.Nodes.JsonObject content) => content.ToJsonString(new() { WriteIndented = true });

    public override void OnRequestPermissionsResult(int code, string[] permissions, Permission[] results)
    {
        if (code == 5)
        {
            if (results.Length > 0 && results.All(r => r == Permission.Granted)) adapters.Search(); else Message(Say.It("Without that permission it is not possible to search nearby."));
            return;
        }
        if (code == 6) { if (Allowed) ChooseFlash(); else Message(Say.It("Without that permission it is not possible to write to the flash drive.")); return; }
        if (code == 3) { SaveNote(); return; }
        if (code == 4 && Allowed) { SwitchAuto(true); return; }
        if (Allowed) Start(code % 10 == 2, code > 10);
        else Message(Say.It("Without that permission it is not possible to record. Allow it in the Android settings of the application OBD Logger."));
    }

    public void SearchAdapters()
    {
        string[] wanted = OperatingSystem.IsAndroidVersionAtLeast(31) ? [Android.Manifest.Permission.BluetoothScan, Android.Manifest.Permission.BluetoothConnect]
            : [Android.Manifest.Permission.AccessFineLocation, Android.Manifest.Permission.AccessCoarseLocation];
        if (wanted.Any(p => CheckSelfPermission(p) != Permission.Granted)) { RequestPermissions(wanted, 5); return; }
        adapters.Search();
    }

    /// <summary>The flash drive that is plugged in; the system asks for consent only where it cannot be written to directly.</summary>
    public void ChooseFlash()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) && CheckSelfPermission(Android.Manifest.Permission.WriteExternalStorage) != Permission.Granted)
        {
            RequestPermissions([Android.Manifest.Permission.WriteExternalStorage], 6);
            return;
        }
        if (Flash.Open(this) is { } open) { UseFlash(open.Folder, open.Name); return; }
        if (Flash.Volumes(this).FirstOrDefault() is not { } volume)
        {
            new AlertDialog.Builder(this).SetMessage(Say.It("No flash drive is visible. Plug it into USB, wait a while and try again. It has to be formatted as FAT32."))!
                .SetPositiveButton(Say.It("OK"), (_, _) => { })!.SetNeutralButton(Say.It("Choose a folder by hand"), (_, _) => AskFolder(new Intent(Intent.ActionOpenDocumentTree)))!.Show();
            return;
        }
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            // A plain question with yes and no, which works even on a radio without a file manager.
            AskFolder(volume.CreateAccessIntent(null) ?? new Intent(Intent.ActionOpenDocumentTree));
            return;
        }
        if (Flash.Own(this) is { } own) { UseFlash(own.Folder, own.Name); return; }
        // Newer systems refuse the drive as a whole.
        var window = volume.CreateOpenDocumentTreeIntent();
        new AlertDialog.Builder(this).SetMessage(Say.It("The flash drive will open. Create a folder Dacia on it, open it and confirm Use this folder."))!
            .SetPositiveButton(Say.It("Open"), (_, _) => AskFolder(window))!.Show();
    }

    void AskFolder(Intent window)
    {
        try { StartActivityForResult(window, 7); }
        catch (ActivityNotFoundException) { OwnFolder(); }
    }

    void OwnFolder()
    {
        if (Flash.Own(this) is { } own) UseFlash(own.Folder, own.Name);
        else Message(Say.It("The system does not allow writing to the flash drive. The drives stay in the memory."));
    }

    protected override void OnActivityResult(int code, Result result, Intent? data)
    {
        base.OnActivityResult(code, result, data);
        if (code != 7) return;
        if (result != Result.Ok || data?.Data is not { } tree) { if (!OperatingSystem.IsAndroidVersionAtLeast(29)) OwnFolder(); return; }
        ContentResolver!.TakePersistableUriPermission(tree, ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        UseFlash(tree.ToString()!, Flash.Volumes(this).FirstOrDefault()?.GetDescription(this) ?? Say.It("flash drive"));
    }

    void UseFlash(string place, string name)
    {
        Flash.Choose(this, place, name);
        recordings.Reload();
        _ = Flash.CopyAsync(ApplicationContext!);
    }

    public void Back() => OnBackPressed();
    public void ShowAdapters() => Open(Adapters);

    public void Message(string text) => new AlertDialog.Builder(this).SetMessage(text)!.SetPositiveButton(Say.It("OK"), (_, _) => { })!.Show();

    public void Stop() => StartService(new Intent(this, typeof(RecordingService)).SetAction(RecordingService.StopAction));

    /// <summary>Offers all files of one name to other applications.</summary>
    public void Send(string name) => Offer(() => new Downloads(ApplicationContext!).Pack(name));

    public void SendAll(string? after, string newest)
    {
        Toast.MakeText(this, Say.It("Packing the drives, it takes a while"), ToastLength.Long)!.Show();
        Offer(() =>
        {
            var file = new Downloads(ApplicationContext!).PackAll(after);
            RecordingService.Settings(ApplicationContext!).Edit()!.PutString(RecordingsPage.LastSent, newest)!.Apply();
            return file;
        });
    }

    async void Offer(Func<Android.Net.Uri> pack)
    {
        try
        {
            var file = await Task.Run(pack);
            var send = new Intent(Intent.ActionSend).SetType("application/zip")!.PutExtra(Intent.ExtraStream, file)!
                .AddFlags(ActivityFlags.GrantReadUriPermission)!;
            send.ClipData = ClipData.NewRawUri("", file);
            StartActivity(Intent.CreateChooser(send, Say.It("Send")));
        }
        catch (Exception e) { Message(Say.With($"It could not be prepared: {e.Message}")); }
    }
}
