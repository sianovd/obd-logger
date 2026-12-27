using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ObdLogger.Desktop;

/// <summary>Five pages as on the phone, chosen on the left.</summary>
sealed class MainWindow : Window
{
    public new const string Name = "Dacia záznam";
    static readonly string[] Names = ["Jízda", "Grafy", "Hodnoty", "Údržba", "Záznamy"];
    const int Care = 3, Recordings = 4;

    public Library Library { get; }
    public Session Session { get; }
    readonly Button[] tabs = new Button[Names.Length];
    readonly TextBlock carName;
    readonly Button carButton;
    readonly ContentControl place = new() { Focusable = false };
    readonly IPage[] pages;
    readonly CarePage care;
    readonly RecordingsPage recordings;
    int shown;
    bool wasRunning, closing;
    Func<CancellationToken, Task<ILink>>? simulated;

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint state);

    public MainWindow(Library library)
    {
        (Library, Session) = (library, new Session(library));
        (Title, Width, Height, MinWidth, MinHeight) = (Name, 1180, 800, 820, 560);
        Background = Ui.Page;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.DarkTitle(this);
        care = new CarePage(this);
        recordings = new RecordingsPage(this);
        pages = [new DrivePage(this), new ChartsPage(Session, library), new ValuesPage(this), care, recordings];

        var root = new DockPanel();
        var bar = new StackPanel { Width = 200, Background = Ui.CardFill };
        DockPanel.SetDock(bar, Dock.Left);
        root.Children.Add(bar);
        root.Children.Add(place);
        var car = new StackPanel();
        Ui.Text(car, 13, Ui.Soft, "Auto, klepnutím změníš");
        carName = Ui.Text(car, 16, Ui.Ink, "", true);
        carButton = Ui.Button(bar, car, Ui.Raised, AskForCar);
        carButton.HorizontalContentAlignment = HorizontalAlignment.Left;
        carButton.Margin = new(12, 16, 12, 20);
        System.Windows.Automation.AutomationProperties.SetName(carButton, "Změnit auto");
        for (var i = 0; i < Names.Length; i++)
        {
            var at = i;
            tabs[i] = Ui.Button(bar, Names[i], Ui.CardFill, () => Open(at), 16, 46);
            tabs[i].HorizontalContentAlignment = HorizontalAlignment.Left;
            tabs[i].Margin = new(12, 0, 12, 4);
        }
        Content = root;

        AllowDrop = true;
        // Text boxes would otherwise refuse the files for themselves.
        PreviewDragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) (e.Effects, e.Handled) = (DragDropEffects.Copy, true); };
        PreviewDrop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { e.Handled = true; Dispatcher.BeginInvoke(() => Import(files)); } };
        Closing += (_, e) => Leaving(e);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { if (wasRunning != Session.Running) Changed(); else pages[shown].Refresh(); };
        timer.Start();
        var flash = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        flash.Tick += (_, _) => LookForFlash();
        flash.Start();
        Changed();
        Open(0);
    }

    bool importing, looking;
    HashSet<string> plugged = [];

    /// <summary>Takes the drives over as soon as the flash drive from the car is plugged in.</summary>
    async void LookForFlash()
    {
        if (looking || importing || Session.Running) return;
        looking = true;
        try
        {
            // A drive that is just waking up can take a while to answer.
            var now = await Task.Run(() => Library.OnFlashDrives().ToHashSet());
            var fresh = now.Except(plugged).ToList();
            plugged = now;
            if (fresh.Count > 0) Import(fresh, true);
        }
        finally { looking = false; }
    }

    public void Open(int page)
    {
        shown = page;
        place.Content = pages[page].View;
        for (var i = 0; i < tabs.Length; i++)
        {
            tabs[i].Background = i == page ? Ui.Raised : Ui.CardFill;
            tabs[i].FontWeight = i == page ? FontWeights.SemiBold : FontWeights.Normal;
        }
        pages[page].Reload();
    }

    void Changed()
    {
        wasRunning = Session.Running;
        // A sleeping computer would end the recording: continuous, system and display required.
        SetThreadExecutionState(wasRunning ? 0x80000003 : 0x80000000);
        carButton.IsEnabled = !wasRunning;
        CarShown();
        if (closing && !wasRunning) Close();
    }

    void CarShown()
    {
        carName.Text = Library.Car.Name;
        pages[shown].Reload();
        MarkCare();
    }

    /// <summary>The tab shows how many things wait to be done now.</summary>
    public void MarkCare()
    {
        var due = 0;
        // The page itself says what is wrong with a book that cannot be read.
        try { due = Library.Car.Foreign ? 0 : Library.Read(Library.Car, b => b.States(Library.Today).Count(s => s.Need == Need.Now)); }
        catch (Exception) { }
        tabs[Care].Content = due == 0 ? Names[Care] : $"{Names[Care]} ({due})";
    }

    void AskForCar()
    {
        if (Ui.Pick("Které auto?", Profiles.Cars.Select(c => c.Foreign ? $"{c.Name} (jen záznam jízdy)" : c.Name)) is not { } chosen) return;
        Library.Choose(Profiles.Cars[chosen]);
        care.Leave();
        CarShown();
    }

    public static void OpenBluetooth() => Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true })?.Dispose();

    public void Simulate(Func<CancellationToken, Task<ILink>> connect) => simulated = connect;

    public void Start(bool check)
    {
        // Without it every start would only leave an empty recording behind.
        if (simulated is null && !Bluetooth.IsOn)
        {
            if (Ui.Ask("Bluetooth je vypnuté, nebo ho tenhle počítač nemá. Bez něj se k adaptéru nepřipojím. Záznamy z telefonu a rádia ale otevřeš i tak.\n\nOtevřít nastavení Bluetooth?")) OpenBluetooth();
            return;
        }
        if (simulated is null && Session.Adapters().Count == 0)
        {
            var paired = Bluetooth.Paired();
            if (paired.Count == 0)
            {
                if (Ui.Ask("Ve Windows ještě není spárovaný žádný adaptér. Zastrč ho do auta, v nastavení zvol Přidat zařízení, Bluetooth, vyber KONNWEI a zadej kód 1234.\n\nOtevřít nastavení Bluetooth?")) OpenBluetooth();
                return;
            }
            if (Ui.Pick("Adaptér jsem nepoznal. Který to je?", paired.Select(p => p.Name)) is not { } chosen) return;
            Session.RememberAdapter(paired[chosen].Address);
        }
        Session.Start(check, simulated);
        Changed();
    }

    /// <param name="quiet">From a flash drive that was only plugged in: tells something only when there was something new,
    /// and leaves the service book alone.</param>
    public async void Import(IReadOnlyList<string> paths, bool quiet = false)
    {
        if (importing) return;
        importing = true;
        try
        {
            Cursor = System.Windows.Input.Cursors.Wait;
            Imported done;
            try { done = await Task.Run(() => Library.Import(paths)); }
            finally { Cursor = null; }
            var replaced = 0;
            foreach (var (car, json, entries) in quiet ? [] : done.Books)
            {
                if (File.Exists(Library.BookFile(car)) && !Ui.Ask($"Nahradit údržbu auta {car.Name} tou ze souboru?\n\nTady je {Library.Read(car, b => b.Entries.Count)} zápisů, v souboru {entries}. Nynější údržba zůstane ve složce Zálohy.")) continue;
                Library.ReplaceBook(car, json);
                replaced++;
            }
            care.Leave();
            carName.Text = Library.Car.Name;
            MarkCare();
            if (done.Recordings > 0) { recordings.List(); Open(Recordings); }
            else if (replaced > 0) Open(Care);
            else pages[shown].Reload();
            if (quiet && done.Recordings + done.Notes == 0) return;

            (int Count, string Name)[] taken = [(done.Recordings, "jízdy"), (done.Notes, "poznámky"), (done.Values, "tabulky hodnot"), (replaced, "údržba")];
            var text = taken.Any(t => t.Count > 0) ? $"Načteno: {string.Join(", ", taken.Where(t => t.Count > 0).Select(t => $"{t.Name} {t.Count}×"))}."
                : done.Known > 0 ? "Nic nového, tohle už tu je." : done.Books.Count > 0 ? "Údržba zůstala, jak byla." : "V souborech jsem nenašel nic z aplikace Dacia záznam.";
            if (done.Problems.Count > 0) text += $"\n\nNepovedlo se:\n{string.Join('\n', done.Problems.Take(8))}";
            Ui.Say(quiet ? $"Flashka z auta. {text}" : text);
        }
        catch (Exception e) { Ui.Say($"Načtení se nepovedlo: {e.Message}"); }
        finally { importing = false; }
    }

    /// <summary>The end of a recording takes a while and must not be cut off.</summary>
    void Leaving(System.ComponentModel.CancelEventArgs e)
    {
        if (!Session.Running) return;
        e.Cancel = true;
        if (closing || !Ui.Ask("Právě se čte z auta. Ukončit to, uložit a zavřít aplikaci?")) return;
        closing = true;
        Session.Stop();
        Open(0);
    }
}
