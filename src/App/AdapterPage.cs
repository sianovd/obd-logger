using Android.Bluetooth;
using Android.Content;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Adapters in reach; a tap connects one, tries it and keeps it for the next drives.</summary>
sealed class AdapterPage : IPage
{
    readonly MainActivity activity;
    readonly ScrollView scroll;
    readonly TextView status;
    readonly Button search;
    readonly LinearLayout list;
    readonly Dictionary<string, PairedDevice> around = [];
    CancellationTokenSource? work;

    public View View => scroll;

    public AdapterPage(MainActivity activity)
    {
        this.activity = activity;
        (scroll, var body) = Ui.Scrolled(activity);
        Ui.Button(body, Say.It("‹ Back to the drive"), 16, Ui.Raised, 48, () => activity.Back());
        Ui.Text(body, 24, Ui.Ink, Say.It("Adapter"), true);
        Ui.Text(body, 15, Ui.Soft, Say.It("Plug the adapter into the car and tap it in the list. If the system asks for a code, it is usually 1234.")).SetPadding(0, 0, 0, activity.Dp(12));
        status = Ui.Text(body, 17, Ui.Ink);
        status.SetPadding(0, 0, 0, activity.Dp(12));
        search = Ui.Button(body, Say.It("Search nearby"), 18, Ui.Blue, 56, () => activity.SearchAdapters());
        list = Ui.Column(activity);
        body.AddView(list);
    }

    public void Refresh()
    {
        var free = work is null && !RecordingService.Running;
        search.Enabled = free;
        search.Alpha = free ? 1 : 0.4f;
    }

    public void Reload()
    {
        if (RecordingService.Running) status.Text = Say.It("A recording is running. The adapter can be changed only after the drive.");
        else if (work is null) status.Text = "";
        Show();
    }

    public void Leave() => work?.Cancel();

    void Show()
    {
        list.RemoveAllViews();
        List<PairedDevice> paired;
        try { paired = RecordingService.Paired(activity); } catch (Java.Lang.SecurityException) { paired = []; }
        var used = RecordingService.Settings(activity).GetString(RecordingService.LastAdapter, null);
        var all = paired.Concat(around.Values).DistinctBy(d => d.Address).Where(d => d.Name != "").ToList();
        var likely = AdapterChoice.Candidates(all, used);
        if (all.Count == 0) Ui.Text(list, 16, Ui.Soft, Say.It("Nothing in sight yet. Try Search nearby."));
        foreach (var d in likely) Item(d);
        // Headphones and phones would only confuse, yet an unknown adapter has to be reachable.
        if (all.Except(likely).ToList() is not { Count: > 0 } others) return;
        Ui.Text(list, 15, Ui.Soft, Say.It("Other devices. Try only one you know to be the adapter.")).SetPadding(0, activity.Dp(8), 0, activity.Dp(8));
        foreach (var d in others) Item(d);

        void Item(PairedDevice d)
        {
            var card = Ui.CardIn(list);
            Ui.Text(card, 18, Ui.Ink, d.Address == used ? $"✓ {d.Name}" : d.Name, true);
            string[] known = [d.Address == used ? Say.It("the one in use") : "", paired.Any(p => p.Address == d.Address) ? Say.It("paired") : "", around.ContainsKey(d.Address) ? Say.It("within reach") : ""];
            Ui.Text(card, 14, Ui.Soft, string.Join(", ", known.Where(k => k != "").Append(Say.With($"address ends with {d.Address[^5..]}"))));
            card.Clickable = card.Focusable = true;
            card.Click += (_, _) => Try(d);
        }
    }

    public async void Search()
    {
        await RunAsync(Say.It("Searching, it takes about 15 seconds…"), async (bluetooth, ct) =>
        {
            around.Clear();
            var found = await AdapterFinder.SearchAsync(activity, bluetooth, ct, d => activity.RunOnUiThread(() => { around[d.Address] = d; Show(); }));
            return found.Count == 0 ? Say.It("No Bluetooth device is within reach. Is the adapter plugged in and location switched on?")
                : AdapterChoice.Candidates(found, null).Count > 0 ? Say.It("Found it. Tap it.") : Say.It("No known adapter is within reach. Is it plugged in and not connected elsewhere?");
        });
    }

    async void Try(PairedDevice d)
    {
        if (RecordingService.Running) { activity.Message(Say.It("A recording is running. The adapter can be changed only after the drive.")); return; }
        await RunAsync(Say.With($"Connecting to {d.Name}…"), async (bluetooth, ct) =>
        {
            using var link = await BluetoothLinks.OpenAsync(activity, bluetooth.GetRemoteDevice(d.Address)!, ct);
            var version = await AdapterChoice.TryAsync(link, CarStore.Garage(activity), ct);
            RecordingService.RememberAdapter(activity, d.Address, d.Name);
            return Say.With($"Done, {d.Name} works ({version}). From now on it is tried first.");
        });
    }

    async Task RunAsync(string doing, Func<BluetoothAdapter, CancellationToken, Task<string>> what)
    {
        if (work is not null || RecordingService.Running) return;
        using var mine = work = new CancellationTokenSource();
        status.Text = doing;
        Refresh();
        try
        {
            var bluetooth = ((BluetoothManager)activity.GetSystemService(Context.BluetoothService)!).Adapter;
            if (bluetooth?.IsEnabled != true) { status.Text = Say.It("Switch Bluetooth on."); return; }
            // The waiting for the car would hold the adapter, or its own search would break this one.
            using var hold = await RecordingService.HoldAsync();
            status.Text = await Task.Run(() => what(bluetooth, mine.Token));
        }
        catch (System.OperationCanceledException) { status.Text = ""; }
        catch (Exception e) { status.Text = Say.With($"It did not work. Is the adapter plugged in and not connected to another device?\n{e.Message}"); }
        finally
        {
            work = null;
            Refresh();
            Show();
        }
    }
}
