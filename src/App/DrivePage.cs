using System.Globalization;
using Android.Graphics;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Start, stop, the owner's note and the numbers that matter.</summary>
sealed class DrivePage : IPage
{
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    static readonly string[] Steps = ["Adaptér", "Auto", "Hodnoty", "Zápis"];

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
        Ui.Text(strange, 20, Ui.Mark, "⚠ Něco je divné", true);
        warnings = Ui.Text(strange, 17, Ui.Ink);
        warnings.SetLineSpacing(0, 1.2f);
        auto = Ui.Button(body, "", 16, Ui.Raised, 52, () => activity.SwitchAuto(!RecordingService.Auto(activity)));
        var notes = Ui.CardIn(body);
        note = new EditText(activity) { Hint = "Co se děje? Napiš cokoliv", TextSize = 17 };
        note.SetTextColor(Ui.Ink);
        note.SetHintTextColor(Ui.Soft);
        note.InputType = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagMultiLine | Android.Text.InputTypes.TextFlagCapSentences;
        notes.AddView(note);
        Ui.Text(notes, 14, Ui.Soft, "Uloží se i čas, místo, počasí a hodnoty z auta. V grafu uvidíš chvíli, kdy jsi začal psát. Za jízdy piš jen jako spolujezdec.").SetPadding(0, 0, 0, activity.Dp(10));
        saveNote = Ui.Button(notes, "Uložit poznámku", 17, Ui.Blue, 52, activity.SaveNote);
        ((LinearLayout.LayoutParams)saveNote.LayoutParameters!).BottomMargin = 0;

        warmth = Ui.Text(body, 16, Ui.Ink);
        warmth.SetPadding(0, 0, 0, activity.Dp(10));
        tiles = Ui.Column(activity);
        body.AddView(tiles);
        (string Key, string Label)[] shown = [("otacky", "Otáčky"), ("rychlost", "Rychlost"), ("chladivo", "Teplota motoru"), ("napeti_adapteru", "Baterie"), ("vynechani", "Vynechání motoru"), ("jede_na_lpg", "Palivo")];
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
        Ui.Text(last, 18, Ui.Ink, "Shrnutí jízdy", true);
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
        car.Text = known is null ? running ? $"Čekám: {shown.Name}. Jiné svoje auto poznám sám." : $"Auto: {shown.Name}  ▾"
            : known.Foreign && !shown.Foreign ? "Auto nepoznávám, zapisuji jen jízdu. Pak ho tu vyber." : $"Auto: {known.Name}";
        car.Alpha = running ? 0.7f : 1;

        adapter.Text = $"Adaptér: {RecordingService.Settings(activity).GetString(RecordingService.LastName, null) ?? "vybrat"}  ▾";
        adapter.Visibility = Shown(!running);
        var byItself = RecordingService.Auto(activity);
        var waiting = !running && RecordingService.Waiting;
        auto.Text = byItself ? "✓ Nahrávám každou jízdu sám" : "Nahrávat každou jízdu samo: vypnuto";
        button.Visibility = Shown(running || !byItself);
        strange.Visibility = Shown(!checking && p?.Alerts?.Count > 0);
        if (p?.Alerts is { Count: > 0 } told) warnings.Text = string.Join("\n\n", told.Reverse().Select(a => $"{a.Title}\n{a.Text}"));

        status.Text = waiting ? "Čekám na auto" : checking ? "Zjišťuji, co auto umí" : !running ? "Připraveno" : state switch
        {
            RecordingState.Connecting => "Hledám adaptér",
            RecordingState.Preparing => "Adaptér odpovídá",
            RecordingState.WaitingForCar => "Čekám na auto",
            RecordingState.Checking => "Auto odpovídá",
            RecordingState.Recording => "Zapisuji",
            _ => "Ukládám záznam",
        };
        detail.Text = waiting ? RecordingService.AdapterAnswers ? "Adaptér je v pořádku. Zapni zapalování, nahrávat začnu sám."
                : $"Nemusíš nic mačkat. Až auto odpoví, začnu nahrávat sám.{(problem.Length > 0 ? $"\n{problem}" : "")}"
            : checking ? "Průběh uvidíš v Hodnotách." : !running ? problem.Length > 0 ? problem : "Zastrč adaptér a zmáčkni Start. Motor zatím nestartuj." : state switch
        {
            RecordingState.Connecting => $"{RecordingService.Trying}{(problem.Length > 0 ? $"\n{problem}" : "")}".Trim(),
            RecordingState.Preparing => "Nastavuji ho.",
            RecordingState.WaitingForCar => "Adaptér je v pořádku. Zapni zapalování, motor nech stát." + Resting(p?.RestingVolts, shown.AgmBattery),
            RecordingState.Checking => "Zkouším hodnoty a čtu uložené chyby. Se startem ještě počkej.",
            RecordingState.Recording => $"{p!.Elapsed:hh\\:mm\\:ss}, {p.PerSecond.Values.Sum():0} hodnot za sekundu." + (p.Latest.GetValueOrDefault("otacky") > 0 ? "" : " Můžeš nastartovat."),
            _ => "Ještě chvíli nevytahuj adaptér.",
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
            Show("otacky", v => v.ToString("0", Czech));
            Show("rychlost", v => $"{v:0} km/h");
            Show("chladivo", v => $"{v:0} °C");
            Show("napeti_adapteru", v => $"{v.ToString("0.0", Czech)} V");
            Show("jede_na_lpg", v => v == 1 ? "LPG" : "Benzín");
            var (_, misfires) = numbers["vynechani"];
            numbers["vynechani"].Tile.Visibility = numbers["jede_na_lpg"].Tile.Visibility = Shown(known?.Makers.Count > 0);
            misfires.Text = p!.Latest.Keys.Any(k => k.StartsWith("vynechani_valec")) ? p.Misfires == 0 ? "0×" : $"⚠ {p.Misfires}×" : "–";
        }
        last.Visibility = Shown(!running && p?.Summary is not null);
        if (!running && p?.Summary is { } lines) summary.Text = string.Join('\n', lines);

        void Show(string name, Func<double, string> format) =>
            numbers[name].Value.Text = p!.Latest.TryGetValue(name, out var v) ? format(v) : "–";
    }

    static string Resting(double? volts, bool agm) => volts is not { } v ? ""
        // The table of charge holds only for that kind of battery.
        : !agm ? $"\nBaterie v klidu {v.ToString("0.0", Czech)} V."
        : $"\nBaterie v klidu {v.ToString("0.0", Czech)} V, "
          + (BatteryWatch.ChargeOf(v) is { } charge ? $"to je asi {charge} % nabití." : "to je pod polovinou nabití.")
          + " Platí to, jen když auto stálo aspoň 6 hodin.";
}
