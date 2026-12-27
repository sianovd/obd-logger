using System.Windows;
using System.Windows.Controls;

namespace ObdLogger.Desktop;

/// <summary>Start, stop, the owner's note and the numbers that matter.</summary>
sealed class DrivePage : IPage
{
    static readonly string[] Steps = ["Adaptér", "Auto", "Hodnoty", "Zápis"];
    readonly MainWindow window;
    readonly Session session;
    readonly TextBlock status, detail, steps, summary, saved, warnings, warmth;
    readonly Button button, saveNote, bluetooth;
    readonly TextBox note;
    readonly FrameworkElement tiles, last;
    readonly Dictionary<string, (FrameworkElement Tile, TextBlock Value)> numbers = [];

    public FrameworkElement View { get; }
    DateTimeOffset? typingFrom;

    public DrivePage(MainWindow window)
    {
        (this.window, session) = (window, window.Session);
        var (scroll, body) = Ui.Scrolled(820);
        View = scroll;
        status = Ui.Text(body, 28, Ui.Ink, bold: true);
        detail = Ui.Text(body, 16, Ui.Soft, below: 6);
        steps = Ui.Text(body, 16, Ui.Ink, below: 6);
        button = Ui.Button(body, "START", Ui.Go, () => { if (session.Running) session.Stop(); else window.Start(false); }, 26, 76);
        button.Margin = new(0, 8, 0, 12);
        bluetooth = Ui.Button(body, "Otevřít nastavení Bluetooth ve Windows", Ui.Raised, MainWindow.OpenBluetooth);
        bluetooth.HorizontalAlignment = HorizontalAlignment.Left;

        warnings = Ui.Text(body, 17, Ui.Mark, below: 10);
        warmth = Ui.Text(body, 16, Ui.Ink, below: 10);
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new(0, 0, -12, 0) };
        body.Children.Add(tiles = grid);
        foreach (var (key, label) in new[] { ("otacky", "Otáčky"), ("rychlost", "Rychlost"), ("chladivo", "Teplota motoru"), ("napeti_adapteru", "Baterie"), ("vynechani", "Vynechání motoru"), ("jede_na_lpg", "Palivo") })
        {
            var tile = Ui.CardIn(grid);
            var card = (Border)tile.Parent;
            card.Margin = new(0, 0, 12, 12);
            Ui.Text(tile, 14, Ui.Soft, label);
            numbers[key] = (card, Ui.Text(tile, 28, Ui.Ink, "–", true));
        }

        var notes = Ui.CardIn(body);
        Ui.Text(notes, 16, Ui.Ink, "Poznámka", true, 6);
        note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, FontSize = 16, MaxLength = 4000 };
        System.Windows.Automation.AutomationProperties.SetName(note, "Co se děje? Napiš cokoliv");
        notes.Children.Add(note);
        saved = Ui.Text(notes, 13, Ui.Soft, below: 8);
        saved.Margin = new(0, 6, 0, 8);
        saveNote = Ui.Button(notes, "Uložit poznámku", Ui.Press, SaveNote);
        saveNote.HorizontalAlignment = HorizontalAlignment.Left;
        saveNote.Margin = new(0);

        var card2 = Ui.CardIn(body);
        last = (FrameworkElement)card2.Parent;
        Ui.Text(card2, 18, Ui.Ink, "Shrnutí jízdy", true, 6);
        summary = Ui.Text(card2, 16, Ui.Ink);
        summary.LineHeight = 25;

        note.TextChanged += (_, _) => Typed();
        Typed();
    }

    void Typed()
    {
        var empty = string.IsNullOrWhiteSpace(note.Text);
        typingFrom = empty ? null : typingFrom ?? DateTimeOffset.Now;
        saveNote.IsEnabled = !empty;
        if (!empty || saved.Text == "") saved.Text = "Uloží se i čas a hodnoty z auta. V grafu uvidíš chvíli, kdy jsi začal psát. Za jízdy piš jen jako spolujezdec.";
    }

    void SaveNote()
    {
        var now = DateTimeOffset.Now;
        try
        {
            window.Library.WriteInfo(OwnerNote.FileName(session.Current, now.LocalDateTime),
                OwnerNote.Create(note.Text, typingFrom ?? now, now, session.Current, session.Latest).ToJsonString(new() { WriteIndented = true }));
        }
        catch (Exception e) { Ui.Say($"Poznámku se nepodařilo uložit: {e.Message}"); return; }
        session.Mark(typingFrom ?? now);
        saved.Text = $"Uloženo v {now:H:mm}.";
        note.Clear();
    }

    public void Reload() => Refresh();

    public void Refresh()
    {
        var (running, checking, p, problem) = (session.Running, session.Checking, session.Latest, session.Problem);
        var state = running && !checking ? p?.State ?? RecordingState.Connecting : RecordingState.Finished;
        // Until the car answers, the name is only what is expected.
        var known = running && !checking ? p?.Car : null;
        var expected = window.Library.Car;

        status.Text = checking ? "Zjišťuji, co auto umí" : !running ? "Připraveno" : state switch
        {
            RecordingState.Connecting => "Hledám adaptér",
            RecordingState.Preparing => "Adaptér odpovídá",
            RecordingState.WaitingForCar => "Čekám na auto",
            RecordingState.Checking => "Auto odpovídá",
            RecordingState.Recording => $"Zapisuji: {(known is { Foreign: true } ? "neznámé auto" : known?.Name)}",
            _ => "Ukládám záznam",
        };
        detail.Text = checking ? "Průběh uvidíš v Hodnotách." : !running ? problem.Length > 0 ? problem : "Zastrč adaptér do auta a zmáčkni Start. Motor zatím nestartuj." : state switch
        {
            RecordingState.Connecting => $"{session.Trying}\n{problem}".Trim(),
            RecordingState.Preparing => "Nastavuji ho.",
            RecordingState.WaitingForCar => "Adaptér je v pořádku. Zapni zapalování, motor nech stát." + Resting(p?.RestingVolts, expected.AgmBattery),
            RecordingState.Checking => "Zkouším hodnoty a čtu uložené chyby. Se startem ještě počkej.",
            RecordingState.Recording => $"{p!.Elapsed:hh\\:mm\\:ss}, {p.PerSecond.Values.Sum():0} hodnot za sekundu." + (p.Latest.GetValueOrDefault("otacky") > 0 ? "" : " Můžeš nastartovat.")
                + (known is { Foreign: true } && !expected.Foreign ? " Auto nepoznávám, zapisuji jen jízdu. Vyber ho pak vlevo nahoře." : ""),
            _ => "Ještě chvíli nevytahuj adaptér.",
        };
        warnings.Text = checking ? "" : string.Join("\n", (p?.Alerts ?? []).Reverse().Select(a => $"⚠ {a.Title}. {a.Text}"));
        warnings.Show(warnings.Text != "");
        bluetooth.Show(problem.Contains("Bluetooth") || problem.Contains("spárovaný"));
        steps.Show(running && !checking && state < RecordingState.Recording);
        var done = state switch { RecordingState.Connecting => 0, RecordingState.Preparing or RecordingState.WaitingForCar => 1, RecordingState.Checking => 2, _ => 3 };
        steps.Text = string.Join("     ", Steps.Select((s, i) => i < done ? $"✓ {s}" : i == done ? $"● {s}" : $"○ {s}"));

        button.Content = running ? "STOP" : "START";
        button.Background = running ? Ui.Halt : Ui.Go;
        button.IsEnabled = !(running && !checking && state >= RecordingState.Finishing);
        tiles.Show(state == RecordingState.Recording);
        warmth.Show(state == RecordingState.Recording && p?.Warmth is not null);
        warmth.Text = p?.Warmth ?? "";
        if (state == RecordingState.Recording)
        {
            Show("otacky", v => v.ToString("0", Ui.Czech));
            Show("rychlost", v => $"{v:0} km/h");
            Show("chladivo", v => $"{v:0} °C");
            Show("napeti_adapteru", v => $"{v.ToString("0.0", Ui.Czech)} V");
            Show("jede_na_lpg", v => v == 1 ? "LPG" : "Benzín");
            numbers["vynechani"].Tile.Show(known?.Makers.Count > 0);
            numbers["jede_na_lpg"].Tile.Show(known?.Makers.Count > 0);
            numbers["vynechani"].Value.Text = p!.Latest.Keys.Any(k => k.StartsWith("vynechani_valec")) ? p.Misfires == 0 ? "0×" : $"⚠ {p.Misfires}×" : "–";
        }
        last.Show(!running && p?.Summary is not null);
        if (!running && p?.Summary is { } lines) summary.Text = string.Join('\n', lines);

        void Show(string name, Func<double, string> format) => numbers[name].Value.Text = p!.Latest.TryGetValue(name, out var v) ? format(v) : "–";
    }

    static string Resting(double? volts, bool agm) => volts is not { } v ? ""
        // The table of charge holds only for that kind of battery.
        : !agm ? $"\nBaterie v klidu {v.ToString("0.0", Ui.Czech)} V."
        : $"\nBaterie v klidu {v.ToString("0.0", Ui.Czech)} V, " + (BatteryWatch.ChargeOf(v) is { } charge ? $"to je asi {charge} % nabití." : "to je pod polovinou nabití.")
          + " Platí to, jen když auto stálo aspoň 6 hodin.";
}
