using System.Globalization;
using Android.Graphics;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Start, stop, the owner's note and the numbers that matter.</summary>
sealed class DrivePage : IPage
{
    static string[] Steps => [Say.It("Adapter"), Say.It("Car"), Say.It("Values"), Say.It("Record")];

    readonly MainActivity activity;
    readonly TextView status, detail, steps, summary, warnings, warmth;
    readonly Button button, saveNote, car, auto, adapter;
    readonly LinearLayout tiles, last, strange;
    readonly Dictionary<string, (View Tile, TextView Value)> numbers = [];
    readonly EditText note;

    public View View { get; }
    public string NoteText => note.Text ?? "";
    public DateTimeOffset? TypingFrom { get; private set; }

    public DrivePage(MainActivity activity)
    {
        this.activity = activity;
        var (scroll, body) = Ui.Scrolled(activity);
        View = scroll;
        car = Ui.Button(body, "", 16, Ui.Raised, 48, () => CarStore.Ask(activity));
        adapter = Ui.Button(body, "", 16, Ui.Raised, 48, activity.ShowAdapters);
        status = Ui.Text(body, 26, Ui.Ink, bold: true);
        detail = Ui.Text(body, 16, Ui.Soft);
        steps = Ui.Text(body, 16, Ui.Ink);
        steps.SetPadding(0, activity.Dp(8), 0, 0);
        Space(body, 14);
        button = Ui.Button(body, "START", 28, Ui.Go, 96, () => { if (RecordingService.Running) activity.Stop(); else activity.Start(false); });
        strange = Ui.CardIn(body);
        Ui.Text(strange, 20, Ui.Mark, Say.It("⚠ Something is strange"), true);
        warnings = Ui.Text(strange, 17, Ui.Ink);
        warnings.SetLineSpacing(0, 1.2f);
        auto = Ui.Button(body, "", 16, Ui.Raised, 52, () => activity.SwitchAuto(!RecordingService.Auto(activity)));
        var notes = Ui.CardIn(body);
        note = new EditText(activity) { Hint = Say.It("What is going on? Write anything"), TextSize = 17 };
        note.SetTextColor(Ui.Ink);
        note.SetHintTextColor(Ui.Soft);
        note.InputType = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagMultiLine | Android.Text.InputTypes.TextFlagCapSentences;
        notes.AddView(note);
        Ui.Text(notes, 14, Ui.Soft, Say.It("The time, place, weather and values from the car are saved too. The chart shows the moment you began to write. While driving, write only as a passenger.")).SetPadding(0, 0, 0, activity.Dp(10));
        saveNote = Ui.Button(notes, Say.It("Save the note"), 17, Ui.Blue, 52, activity.SaveNote);
        ((LinearLayout.LayoutParams)saveNote.LayoutParameters!).BottomMargin = 0;

        warmth = Ui.Text(body, 16, Ui.Ink);
        warmth.SetPadding(0, 0, 0, activity.Dp(10));
        tiles = Ui.Column(activity);
        body.AddView(tiles);
        (string Key, string Label)[] shown = [("engine_speed", Say.It("Revs")), ("speed", Say.It("Speed")), ("coolant", Say.It("Engine temperature")), ("adapter_voltage", Say.It("Battery")), ("misfires", Say.It("Engine misfires")), ("on_lpg", Say.It("Fuel"))];
        for (var i = 0; i < shown.Length; i += 2)
        {
            var row = new LinearLayout(activity);
            tiles.AddView(row);
            foreach (var (key, label) in shown.Skip(i).Take(2))
            {
                var tile = Ui.Column(activity);
                tile.Background = Ui.Fill(activity, Ui.Card);
                tile.SetPadding(activity.Dp(14), activity.Dp(10), activity.Dp(14), activity.Dp(10));
                Ui.Text(tile, 14, Ui.Soft, label);
                var value = Ui.Text(tile, 26, Ui.Ink, "–", true);
                row.AddView(tile, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1)
                    { BottomMargin = activity.Dp(12), RightMargin = key == shown[i].Key ? activity.Dp(12) : 0 });
                numbers[key] = (tile, value);
            }
        }

        last = Ui.CardIn(body);
        Ui.Text(last, 18, Ui.Ink, Say.It("Summary of the drive"), true);
        summary = Ui.Text(last, 16, Ui.Ink);
        summary.SetLineSpacing(0, 1.25f);
        summary.SetPadding(0, activity.Dp(6), 0, 0);

        note.TextChanged += (_, _) => Typed();
        Typed();
        Reload();
    }

    static void Space(ViewGroup parent, int height) => parent.AddView(new View(parent.Context), new LinearLayout.LayoutParams(1, parent.Context!.Dp(height)));

    void Typed()
    {
        var empty = string.IsNullOrWhiteSpace(note.Text);
        TypingFrom = empty ? null : TypingFrom ?? DateTimeOffset.Now;
        saveNote.Enabled = !empty;
        saveNote.Alpha = empty ? 0.4f : 1;
    }

    public void ClearNote()
    {
        note.Text = "";
        note.ClearFocus();
        ((Android.Views.InputMethods.InputMethodManager)activity.GetSystemService(Android.Content.Context.InputMethodService)!).HideSoftInputFromWindow(note.WindowToken, 0);
    }

    public void Reload() => Refresh();

    static ViewStates Shown(bool yes) => yes ? ViewStates.Visible : ViewStates.Gone;

    public void Refresh()
    {
        var running = RecordingService.Running;
        var checking = running && RecordingService.Check is not null;
        var p = RecordingService.Latest;
        var state = running && !checking ? p?.State ?? RecordingState.Connecting : RecordingState.Finished;
        var problem = RecordingService.Problem;

        // Until the car answers, the name is only what is expected.
        var shown = CarStore.Current(activity);
        var known = running && !checking ? p?.Car : null;
        car.Text = known is null ? running ? Say.With($"Waiting for: {shown.Title}. Another car of yours is recognized by itself.") : Say.With($"Car: {shown.Title}  ▾")
            : known.Foreign && !shown.Foreign ? Say.It("This car is not known, only the drive is recorded. Choose the car here afterwards.") : Say.With($"Car: {known.Title}");
        car.Alpha = running ? 0.7f : 1;

        adapter.Text = Say.With($"Adapter: {RecordingService.Settings(activity).GetString(RecordingService.LastName, null) ?? Say.It("choose")}  ▾");
        adapter.Visibility = Shown(!running);
        var byItself = RecordingService.Auto(activity);
        var waiting = !running && RecordingService.Waiting;
        auto.Text = byItself ? Say.It("✓ Every drive is recorded by itself") : Say.It("Record every drive by itself: off");
        button.Visibility = Shown(running || !byItself);
        strange.Visibility = Shown(!checking && p?.Alerts?.Count > 0);
        if (p?.Alerts is { Count: > 0 } told) warnings.Text = string.Join("\n\n", told.Reverse().Select(a => $"{a.Title}\n{a.Text}"));

        status.Text = waiting ? Say.It("Waiting for the car") : checking ? Say.It("Finding out what the car can do") : !running ? Say.It("Ready") : state switch
        {
            RecordingState.Connecting => Say.It("Looking for the adapter"),
            RecordingState.Preparing => Say.It("The adapter answers"),
            RecordingState.WaitingForCar => Say.It("Waiting for the car"),
            RecordingState.Checking => Say.It("The car answers"),
            RecordingState.Recording => Say.It("Recording"),
            _ => Say.It("Saving the recording"),
        };
        detail.Text = waiting ? RecordingService.AdapterAnswers ? Say.It("The adapter is fine. Switch the ignition on, recording starts by itself.")
                : Say.With($"There is nothing to press. Recording starts by itself once the car answers.{(problem.Length > 0 ? $"\n{problem}" : "")}")
            : checking ? Say.It("The progress is under Values.") : !running ? problem.Length > 0 ? problem : Say.It("Plug the adapter in and press Start. Do not start the engine yet.") : state switch
        {
            RecordingState.Connecting => $"{RecordingService.Trying}{(problem.Length > 0 ? $"\n{problem}" : "")}".Trim(),
            RecordingState.Preparing => Say.It("Setting it up."),
            RecordingState.WaitingForCar => Say.It("The adapter is fine. Switch the ignition on, leave the engine off.") + Resting(p?.RestingVolts, shown.AgmBattery),
            RecordingState.Checking => Say.It("Trying the values and reading stored faults. Wait a little before starting the engine."),
            RecordingState.Recording => Say.With($"{p!.Elapsed:hh\\:mm\\:ss}, {p.PerSecond.Values.Sum():0} values a second.") + (p.Latest.GetValueOrDefault("engine_speed") > 0 ? "" : Say.It(" You can start the engine.")),
            _ => Say.It("Do not unplug the adapter yet."),
        };
        steps.Visibility = Shown(running && !checking && state < RecordingState.Recording);
        var done = state switch { RecordingState.Connecting => 0, RecordingState.Preparing or RecordingState.WaitingForCar => 1, RecordingState.Checking => 2, _ => 3 };
        steps.Text = string.Join("   ", Steps.Select((s, i) => i < done ? $"✓ {s}" : i == done ? $"● {s}" : $"○ {s}"));

        var finishing = running && !checking && state >= RecordingState.Finishing;
        button.Text = running ? "STOP" : "START";
        button.Enabled = !finishing;
        button.Alpha = finishing ? 0.4f : 1;
        if (!Equals(button.Tag?.ToString(), button.Text)) { button.Tag = button.Text; button.Background = Ui.Fill(activity, running ? Ui.Halt : Ui.Go); }
        var recording = state == RecordingState.Recording;
        tiles.Visibility = Shown(recording);
        warmth.Visibility = Shown(recording && p?.Warmth is not null);
        warmth.Text = p?.Warmth;
        if (recording)
        {
            Show("engine_speed", v => v.ToString("0", Say.Culture));
            Show("speed", v => $"{v:0} km/h");
            Show("coolant", v => $"{v:0} °C");
            Show("adapter_voltage", v => $"{v.ToString("0.0", Say.Culture)} V");
            Show("on_lpg", v => v == 1 ? "LPG" : Say.It("Petrol"));
            var (_, misfires) = numbers["misfires"];
            numbers["misfires"].Tile.Visibility = numbers["on_lpg"].Tile.Visibility = Shown(known?.Makers.Count > 0);
            misfires.Text = p!.Latest.Keys.Any(k => k.StartsWith("misfires_cylinder")) ? p.Misfires == 0 ? "0×" : $"⚠ {p.Misfires}×" : "–";
        }
        last.Visibility = Shown(!running && p?.Summary is not null);
        if (!running && p?.Summary is { } lines) summary.Text = string.Join('\n', lines);

        void Show(string name, Func<double, string> format) =>
            numbers[name].Value.Text = p!.Latest.TryGetValue(name, out var v) ? format(v) : "–";
    }

    static string Resting(double? volts, bool agm) => volts is not { } v ? ""
        // The table of charge holds only for that kind of battery.
        : !agm ? Say.With($"\nBattery at rest {v.ToString("0.0", Say.Culture)} V.")
        : Say.With($"\nBattery at rest {v.ToString("0.0", Say.Culture)} V, ")
          + (BatteryWatch.ChargeOf(v) is { } charge ? Say.With($"that is about {charge} % charged.") : Say.It("that is less than half charged."))
          + Say.It(" This holds only if the car stood for at least 6 hours.");
}
