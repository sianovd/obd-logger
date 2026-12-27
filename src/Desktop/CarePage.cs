using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace ObdLogger.Desktop;

/// <summary>What the car needs, what was done to it, and a form for writing it down.</summary>
sealed class CarePage : IPage
{
    readonly MainWindow window;
    readonly Library library;
    readonly StackPanel body;
    readonly ScrollViewer scroll;
    bool inside;
    /// <summary>The list a detail was opened from.</summary>
    Action home;

    public FrameworkElement View => scroll;

    public CarePage(MainWindow window)
    {
        (this.window, library) = (window, window.Library);
        (scroll, body) = Ui.Scrolled(860);
        home = List;
    }

    public void Refresh() { }
    public void Reload() { if (!inside) List(); }
    /// <summary>An open detail belongs to the car that was shown before.</summary>
    public void Leave() => inside = false;

    CarProfile Car => library.Car;
    T Read<T>(Func<Maintenance, T> read) => library.Read(Car, read);
    void Change(Action<Maintenance> change) { library.Change(Car, change); window.MarkCare(); }

    void Clear(bool deeper, Action? back = null)
    {
        inside = deeper;
        body.Children.Clear();
        scroll.ScrollToTop();
        if (deeper) Ui.Button(body, Say.It("‹ Back"), Ui.Raised, back ?? home).HorizontalAlignment = HorizontalAlignment.Left;
    }

    void Heading(string text) => Ui.Text(body, 18, Ui.Ink, text, true, 8).Margin = new(0, 12, 0, 8);

    void List()
    {
        home = List;
        Clear(false);
        Ui.Text(body, 24, Ui.Ink, Say.With($"Upkeep: {Car.Title}"), true, 12);
        if (Car.Foreign) { Ui.Text(body, 16, Ui.Soft, Say.It("The upkeep of somebody else's car is not kept.")); return; }
        List<CareState> states;
        (double Km, bool Estimated)? km;
        List<Entry> entries;
        try { (states, km, entries) = Read(b => (b.States(Library.Today), b.MileageOn(Library.Today), b.Entries.ToList())); }
        catch (Exception e) { Ui.Text(body, 16, Ui.Ink, Say.With($"The service book cannot be read: {e.Message}\nFile: {library.BookFile(Car)}")); return; }
        Ui.Item(body, km is { } k ? k.Estimated ? Say.With($"About {Rounded(k.Km).ToString("N0", Say.Culture)} km") : $"{k.Km.ToString("N0", Say.Culture)} km" : Say.It("Mileage not known"),
            Say.It("Tap to enter the odometer reading. If the car can send it, a recording fills it in by itself."), Ui.Ink, EditMileage);
        var row = Ui.Row(body);
        Ui.Button(row, Say.It("Write down a repair"), Ui.Press, () => Write(null));
        Ui.Button(row, Say.It("Add another thing to watch"), Ui.Raised, () => EditCare(null));
        Ui.Button(row, Say.It("Save a copy of the service book"), Ui.Raised, Export);
        foreach (var (need, title, color) in new[] { (Need.Now, Say.It("⚠ Do now"), Ui.Critical), (Need.Soon, Say.It("Soon"), Ui.Mark), (Need.Unknown, Say.It("Fill in"), Ui.Blue), (Need.Look, "", Ui.Mark), (Need.Fine, Say.It("In order"), Ui.Soft), (Need.Off, Say.It("Not watched"), Ui.Soft) })
        {
            var some = states.Where(s => s.Need == need).ToList();
            if (some.Count == 0) continue;
            // Parts that wear are many and none is urgent, so the list shows them as one card.
            if (need == Need.Look) { Ui.Item(body, Say.With($"Check at the garage ({some.Count})"), Say.It("Parts that wear with time. Tap to see the list for the mechanic."), color, Look); continue; }
            Heading($"{title} ({some.Count})");
            foreach (var s in some) Ui.Item(body, s.Care.Title, s.Text, color, () => Detail(s.Care.Id));
        }
        Heading(Say.It("What was done to the car"));
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, List);
    }

    void Export()
    {
        var pick = new Microsoft.Win32.SaveFileDialog { FileName = $"service-book-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json", Filter = Say.It("Service book|*.json") };
        if (pick.ShowDialog(window) != true) return;
        try { Change(_ => { }); File.Copy(library.BookFile(Car), pick.FileName, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Ui.Tell(Say.With($"The copy could not be saved: {e.Message}")); }
    }

    void Look()
    {
        home = Look;
        Clear(true, List);
        Ui.Text(body, 24, Ui.Ink, Say.It("Check at the garage"), true);
        Ui.Text(body, 15, Ui.Soft, Say.It("It does not mean they are bad. Either they have served their time, or it is not known when they were changed."), below: 6);
        foreach (var area in Read(b => b.States(Library.Today)).Where(s => s.Need == Need.Look).GroupBy(s => s.Care.Area))
        {
            Heading(Say.It(area.Key));
            foreach (var s in area) Ui.Item(body, s.Care.Title, $"{s.Text} {s.Care.ShownNote}".Trim(), Ui.Mark, () => Detail(s.Care.Id));
        }
    }

    static double Rounded(double km) => Math.Round(km / 10) * 10;

    void Record(Entry e, Action after)
    {
        var name = e.Care == "" ? Say.It("Repair") : Read(b => b.Cares.FirstOrDefault(c => c.Id == e.Care)?.Title) ?? Say.It("Upkeep");
        var when = (e.Checked ? Say.It("Checked on ") : "") + Maintenance.Show(e.Date) + (e.Km is { } km ? $", {km.ToString("N0", Say.Culture)} km" : "");
        Ui.Item(body, e.Care == "" ? Maintenance.Shown(e) : name, e.Care == "" || e.Text == "" ? when : $"{when}\n{Maintenance.Shown(e)}", Ui.Soft, () =>
        {
            if (!Ui.Ask(Say.With($"{name}\n{when}\n{Maintenance.Shown(e)}\n\nDelete this entry?"))) return;
            Change(b => b.Entries.Remove(e));
            after();
        });
    }

    void Detail(string id)
    {
        Clear(true);
        var (state, entries) = Read(b => (b.StateOf(b.Cares.First(c => c.Id == id), Library.Today), b.Entries.Where(e => e.Care == id).ToList()));
        var care = state.Care;
        Ui.Text(body, 24, Ui.Ink, care.Title, true);
        Ui.Text(body, 17, Ui.Ink, state.Text, below: 6);
        var usual = Maintenance.Usual(care);
        Ui.Text(body, 15, Ui.Soft, ((usual == "" || care.Wears ? "" : Say.With($"Watched: {usual}. ")) + care.ShownNote).Trim(), below: 14);
        var row = Ui.Row(body);
        if (id == Maintenance.Tyres)
            foreach (var kind in new[] { Maintenance.Winter, Maintenance.Summer, Maintenance.AllYear }) Ui.Button(row, Say.With($"Fitted: {Say.It(kind)}"), Ui.Press, () => Write(care, kind));
        else Ui.Button(row, care.Wears ? Say.It("Changed, write it down") : Say.It("Done, write it down"), Ui.Go, () => Write(care));
        if (care.Wears) Ui.Button(row, Say.It("Checked, it is fine"), Ui.Press, () => Write(care, looked: true));
        if (id is not (Maintenance.Tyres or Maintenance.Battery)) Ui.Button(row, care.Wears ? Say.It("Change the usual life") : Say.It("Change the interval"), Ui.Raised, () => EditCare(care));
        Ui.Button(row, care.Watched ? Say.It("Stop watching") : Say.It("Watch again"), Ui.Raised, () => { Replace(care, care with { Watched = !care.Watched }); home(); });
        if (entries.Count > 0) Heading(Say.It("Written down"));
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, () => Detail(id));
    }

    void Replace(Care old, Care now) => Change(b => b.Cares[b.Cares.FindIndex(c => c.Id == old.Id)] = now);

    /// <summary>A care that was done, or a one-off repair when there is none.</summary>
    void Write(Care? care, string tyres = "", bool looked = false)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care is null ? Say.It("Write down a repair") : tyres == "" ? care.Title : Say.With($"Fitting {Say.It(tyres)} tyres"), true, 12);
        Ui.Text(body, 15, Ui.Soft, Say.It("When"), below: 4);
        var date = new DatePicker { SelectedDate = DateTime.Today, DisplayDateEnd = DateTime.Today, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 12), FontSize = 16 };
        body.Children.Add(date);
        var known = Read(b => b.MileageOn(Library.Today));
        var guess = known is { Estimated: true } g ? Say.With($"About {Rounded(g.Km).ToString("N0", Say.Culture)} km today. Leave it empty if you do not know.") : Say.It("If you do not know, delete it.");
        var suggested = known is { Estimated: false } k ? $"{k.Km:0}" : "";
        var km = Input(Say.With($"Mileage at that time. {guess}"), suggested, true);
        var text = Input(care is null ? Say.It("What was repaired, where and for how much") : Say.It("Note: brand, garage, price"), "", false);
        Save(() =>
        {
            if (care is null && string.IsNullOrWhiteSpace(text.Text)) { Ui.Tell(Say.It("Write what was repaired.")); return; }
            if (date.SelectedDate is not { } picked || picked > DateTime.Today) { Ui.Tell(Say.It("Choose the day when it was.")); return; }
            var day = DateOnly.FromDateTime(picked);
            if (!Number(km, out var typed)) { Ui.Tell(Say.It("Enter the mileage as a whole number, or delete it.")); return; }
            // The offered number belongs to today, not to an earlier day.
            if (day != Library.Today && km.Text == suggested && suggested != "") { Ui.Tell(Say.It("For an earlier date rewrite the mileage too, or delete it.")); return; }
            var note = string.Join(". ", new[] { tyres, text.Text.Trim() }.Where(t => t != ""));
            double? entered = typed;
            if (typed is null && day == Library.Today && known is { Estimated: true } estimate)
                (entered, note) = (Rounded(estimate.Km), note == "" ? Maintenance.Estimate : $"{note}. {Maintenance.Estimate}");
            var wrong = false;
            Change(b =>
            {
                // An untouched estimate is no reading of the odometer.
                if (typed is { } reading && km.Text != suggested && !b.SetMileage(day, reading)) { wrong = true; return; }
                b.Entries.Add(new(care?.Id ?? "", Maintenance.Iso(day), entered, note, looked));
                if (care?.Id == Maintenance.Plugs) b.Misfires = null;
                if (care?.Id == Maintenance.Battery) b.StartVolts = null;
            });
            if (wrong) Ui.Tell(Say.It("This mileage does not agree with what is written down for another day.")); else home();
        });
    }

    void EditMileage()
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, Say.It("Odometer today"), true, 12);
        var km = Input(Say.It("Kilometres"), "", true);
        Save(() =>
        {
            var right = false;
            if (Number(km, out var v) && v is { } reading) Change(b => right = b.SetMileage(Library.Today, reading));
            if (right) List(); else Ui.Tell(Say.It("Enter a whole number from the odometer, not less than the last one written down."));
        });
    }

    void EditCare(Care? care)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care?.Title ?? Say.It("What else to watch"), true, 12);
        var name = care is null ? Input(Say.It("Name"), "", false) : null;
        var km = Input(Say.It("Every how many kilometres (optional)"), care?.Km?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        var months = Input(Say.It("Every how many months (optional)"), care?.Months?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        Save(() =>
        {
            if (!Number(km, out var k) || !Number(months, out var m)) { Ui.Tell(Say.It("Enter the kilometres and months as whole numbers, or delete them.")); return; }
            (k, m) = (k == 0 ? null : k, m == 0 ? null : m > 600 ? 600 : m);
            if (name is not null && string.IsNullOrWhiteSpace(name.Text) || k is null && m is null) { Ui.Tell(Say.It("Fill in the name and at least the kilometres or the months.")); return; }
            if (care is not null) Replace(care, care with { Km = k, Months = m });
            else Change(b => b.Cares.Add(new($"own_{DateTime.Now:yyyyMMddHHmmss}", name!.Text.Trim(), k, m, "")));
            home();
        });
    }

    void Save(Action save)
    {
        var button = Ui.Button(body, Say.It("Save"), Ui.Go, save, 18, 48);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.MinWidth = 180;
    }

    /// <summary>Empty is right too; spaces between thousands do not matter.</summary>
    static bool Number(TextBox from, out int? number)
    {
        var text = string.Concat(from.Text.Where(c => !char.IsWhiteSpace(c)));
        number = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
        return text == "" || number is not null;
    }

    TextBox Input(string label, string value, bool number)
    {
        Ui.Text(body, 15, Ui.Soft, label, below: 4);
        var input = new TextBox { Text = value, FontSize = 16, Margin = new(0, 0, 0, 12), HorizontalAlignment = number ? HorizontalAlignment.Left : HorizontalAlignment.Stretch };
        if (number) (input.Width, input.MaxLength) = (220, 9);
        else (input.AcceptsReturn, input.TextWrapping) = (true, TextWrapping.Wrap);
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        body.Children.Add(input);
        return input;
    }
}
