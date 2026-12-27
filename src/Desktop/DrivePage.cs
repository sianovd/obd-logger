using System.Windows;
using System.Windows.Controls;

namespace ObdLogger.Desktop;

/// <summary>Start, stop, the owner's note and the numbers that matter.</summary>
sealed class DrivePage : IPage
{
    static string[] Steps => [Say.It("Adapter"), Say.It("Car"), Say.It("Values"), Say.It("Record")];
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
        bluetooth = Ui.Button(body, Say.It("Open the Bluetooth settings of Windows"), Ui.Raised, MainWindow.OpenBluetooth);
        bluetooth.HorizontalAlignment = HorizontalAlignment.Left;

        warnings = Ui.Text(body, 17, Ui.Mark, below: 10);
        warmth = Ui.Text(body, 16, Ui.Ink, below: 10);
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new(0, 0, -12, 0) };
        body.Children.Add(tiles = grid);
        foreach (var (key, label) in new[] { ("engine_speed", Say.It("Revs")), ("speed", Say.It("Speed")), ("coolant", Say.It("Engine temperature")), ("adapter_voltage", Say.It("Battery")), ("misfires", Say.It("Engine misfires")), ("on_lpg", Say.It("Fuel")) })
        {
            var tile = Ui.CardIn(grid);
            var card = (Border)tile.Parent;
            card.Margin = new(0, 0, 12, 12);
            Ui.Text(tile, 14, Ui.Soft, label);
            numbers[key] = (card, Ui.Text(tile, 28, Ui.Ink, "–", true));
        }

        var notes = Ui.CardIn(body);
        Ui.Text(notes, 16, Ui.Ink, Say.It("Note"), true, 6);
        note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, FontSize = 16, MaxLength = 4000 };
        System.Windows.Automation.AutomationProperties.SetName(note, Say.It("What is going on? Write anything"));
        notes.Children.Add(note);
        saved = Ui.Text(notes, 13, Ui.Soft, below: 8);
        saved.Margin = new(0, 6, 0, 8);
        saveNote = Ui.Button(notes, Say.It("Save the note"), Ui.Press, SaveNote);
        saveNote.HorizontalAlignment = HorizontalAlignment.Left;
        saveNote.Margin = new(0);

        var card2 = Ui.CardIn(body);
        last = (FrameworkElement)card2.Parent;
        Ui.Text(card2, 18, Ui.Ink, Say.It("Summary of the drive"), true, 6);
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
        if (!empty || saved.Text == "") saved.Text = Say.It("The time and values from the car are saved too. The chart shows the moment you began to write. While driving, write only as a passenger.");
    }

    void SaveNote()
    {
        var now = DateTimeOffset.Now;
        try
        {
            window.Library.WriteInfo(OwnerNote.FileName(session.Current, now.LocalDateTime),
                OwnerNote.Create(note.Text, typingFrom ?? now, now, session.Current, session.Latest).ToJsonString(new() { WriteIndented = true }));
        }
        catch (Exception e) { Ui.Tell(Say.With($"The note could not be saved: {e.Message}")); return; }
        session.Mark(typingFrom ?? now);
        saved.Text = Say.With($"Saved at {now:H:mm}.");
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

        status.Text = checking ? Say.It("Finding out what the car can do") : !running ? Say.It("Ready") : state switch
        {
            RecordingState.Connecting => Say.It("Looking for the adapter"),
            RecordingState.Preparing => Say.It("The adapter answers"),
            RecordingState.WaitingForCar => Say.It("Waiting for the car"),
            RecordingState.Checking => Say.It("The car answers"),
            RecordingState.Recording => Say.With($"Recording: {(known is { Foreign: true } ? Say.It("unknown car") : known?.Title)}"),
            _ => Say.It("Saving the recording"),
        };
        detail.Text = checking ? Say.It("The progress is under Values.") : !running ? problem.Length > 0 ? problem : Say.It("Plug the adapter into the car and press Start. Do not start the engine yet.") : state switch
        {
            RecordingState.Connecting => $"{session.Trying}\n{problem}".Trim(),
            RecordingState.Preparing => Say.It("Setting it up."),
            RecordingState.WaitingForCar => Say.It("The adapter is fine. Switch the ignition on, leave the engine off.") + Resting(p?.RestingVolts, expected.AgmBattery),
            RecordingState.Checking => Say.It("Trying the values and reading stored faults. Wait a little before starting the engine."),
            RecordingState.Recording => Say.With($"{p!.Elapsed:hh\\:mm\\:ss}, {p.PerSecond.Values.Sum():0} values a second.") + (p.Latest.GetValueOrDefault("engine_speed") > 0 ? "" : Say.It(" You can start the engine."))
                + (known is { Foreign: true } && !expected.Foreign ? Say.It(" This car is not known, only the drive is recorded. Choose it at the top left afterwards.") : ""),
            _ => Say.It("Do not unplug the adapter yet."),
        };
        warnings.Text = checking ? "" : string.Join("\n", (p?.Alerts ?? []).Reverse().Select(a => $"⚠ {a.Title}. {a.Text}"));
        warnings.Show(warnings.Text != "");
        bluetooth.Show(problem.Contains("Bluetooth") || problem.Contains(Say.It("paired")));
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
            Show("engine_speed", v => v.ToString("0", Say.Culture));
            Show("speed", v => $"{v:0} km/h");
            Show("coolant", v => $"{v:0} °C");
            Show("adapter_voltage", v => $"{v.ToString("0.0", Say.Culture)} V");
            Show("on_lpg", v => v == 1 ? "LPG" : Say.It("Petrol"));
            numbers["misfires"].Tile.Show(known?.Makers.Count > 0);
            numbers["on_lpg"].Tile.Show(known?.Makers.Count > 0);
            numbers["misfires"].Value.Text = p!.Latest.Keys.Any(k => k.StartsWith("misfires_cylinder")) ? p.Misfires == 0 ? "0×" : $"⚠ {p.Misfires}×" : "–";
        }
        last.Show(!running && p?.Summary is not null);
        if (!running && p?.Summary is { } lines) summary.Text = string.Join('\n', lines);

        void Show(string name, Func<double, string> format) => numbers[name].Value.Text = p!.Latest.TryGetValue(name, out var v) ? format(v) : "–";
    }

    static string Resting(double? volts, bool agm) => volts is not { } v ? ""
        // The table of charge holds only for that kind of battery.
        : !agm ? Say.With($"\nBattery at rest {v.ToString("0.0", Say.Culture)} V.")
        : Say.With($"\nBattery at rest {v.ToString("0.0", Say.Culture)} V, ") + (BatteryWatch.ChargeOf(v) is { } charge ? Say.With($"that is about {charge} % charged.") : Say.It("that is less than half charged."))
          + Say.It(" This holds only if the car stood for at least 6 hours.");
}
