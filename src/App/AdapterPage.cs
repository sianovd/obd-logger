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
        Ui.Button(body, "‹ Zpět na jízdu", 16, Ui.Raised, 48, () => activity.Back());
        Ui.Text(body, 24, Ui.Ink, "Adaptér", true);
        Ui.Text(body, 15, Ui.Soft, "Zastrč adaptér do auta a klepni na něj v seznamu. Kdyby se systém ptal na kód, bývá to 1234.").SetPadding(0, 0, 0, activity.Dp(12));
        status = Ui.Text(body, 17, Ui.Ink);
        status.SetPadding(0, 0, 0, activity.Dp(12));
        search = Ui.Button(body, "Hledat v okolí", 18, Ui.Blue, 56, () => activity.SearchAdapters());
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
        if (RecordingService.Running) status.Text = "Právě nahrávám. Adaptér jde změnit až po jízdě.";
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
        if (all.Count == 0) Ui.Text(list, 16, Ui.Soft, "Zatím nic nevidím. Zkus Hledat v okolí.");
        foreach (var d in likely) Item(d);
        // Headphones and phones would only confuse, yet an unknown adapter has to be reachable.
        if (all.Except(likely).ToList() is not { Count: > 0 } others) return;
        Ui.Text(list, 15, Ui.Soft, "Ostatní zařízení. Zkoušej jen to, o kterém víš, že je to adaptér.").SetPadding(0, activity.Dp(8), 0, activity.Dp(8));
        foreach (var d in others) Item(d);

        void Item(PairedDevice d)
        {
            var card = Ui.CardIn(list);
            Ui.Text(card, 18, Ui.Ink, d.Address == used ? $"✓ {d.Name}" : d.Name, true);
            string[] known = [d.Address == used ? "tenhle používám" : "", paired.Any(p => p.Address == d.Address) ? "spárovaný" : "", around.ContainsKey(d.Address) ? "je v okolí" : ""];
            Ui.Text(card, 14, Ui.Soft, string.Join(", ", known.Where(k => k != "").Append($"konec adresy {d.Address[^5..]}")));
            card.Clickable = card.Focusable = true;
            card.Click += (_, _) => Try(d);
        }
    }

    public async void Search()
    {
        await RunAsync("Hledám, trvá to asi 15 sekund…", async (bluetooth, ct) =>
        {
            around.Clear();
            var found = await AdapterFinder.SearchAsync(activity, bluetooth, ct, d => activity.RunOnUiThread(() => { around[d.Address] = d; Show(); }));
            return found.Count == 0 ? "V okolí nevidím žádné Bluetooth. Je adaptér zastrčený a zapnutá poloha?"
                : AdapterChoice.Candidates(found, null).Count > 0 ? "Našel jsem ho. Klepni na něj." : "Známý adaptér v okolí není. Je zastrčený a není připojený jinam?";
        });
    }

    async void Try(PairedDevice d)
    {
        if (RecordingService.Running) { activity.Message("Právě nahrávám. Adaptér jde změnit až po jízdě."); return; }
        await RunAsync($"Připojuji {d.Name}…", async (bluetooth, ct) =>
        {
            using var link = await BluetoothLinks.OpenAsync(activity, bluetooth.GetRemoteDevice(d.Address)!, ct);
            var version = await AdapterChoice.TryAsync(link, CarStore.Garage(activity), ct);
            RecordingService.RememberAdapter(activity, d.Address, d.Name);
            return $"Hotovo, {d.Name} funguje ({version}). Od teď zkouším první jeho.";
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
            if (bluetooth?.IsEnabled != true) { status.Text = "Zapni Bluetooth."; return; }
            // The waiting for the car would hold the adapter, or its own search would break this one.
            using var hold = await RecordingService.HoldAsync();
            status.Text = await Task.Run(() => what(bluetooth, mine.Token));
        }
        catch (System.OperationCanceledException) { status.Text = ""; }
        catch (Exception e) { status.Text = $"Nepovedlo se to. Je adaptér zastrčený a není připojený v jiném zařízení?\n{e.Message}"; }
        finally
        {
            work = null;
            Refresh();
            Show();
        }
    }
}
