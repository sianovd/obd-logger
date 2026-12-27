using System.Globalization;
using Android.Graphics;
using Android.Views;

namespace ObdLogger.App;

/// <summary>What the car needs, what was done to it, and a form for writing it down.</summary>
sealed class CarePage : IPage
{
    readonly MainActivity activity;
    readonly LinearLayout body;
    readonly ScrollView scroll;
    bool inside;
    /// <summary>Where the back button leads, and the list a detail was opened from.</summary>
    Action up, home;

    public View View => scroll;

    public CarePage(MainActivity activity)
    {
        this.activity = activity;
        (scroll, body) = Ui.Scrolled(activity);
        up = home = List;
    }

    public void Refresh() { }
    public void Reload() { if (!inside) List(); }

    public bool Back()
    {
        if (!inside) return false;
        up();
        return true;
    }

    CarProfile Car => CarStore.Current(activity);
    void Change(Action<Maintenance> change) { ServiceBook.Change(activity.ApplicationContext!, Car, change); activity.MarkCare(); }
    T Read<T>(Func<Maintenance, T> read) => ServiceBook.Read(activity.ApplicationContext!, Car, read);

    /// <summary>An open detail belongs to the car that was shown before.</summary>
    public void Leave() => inside = false;

    void Clear(bool deeper, Action? back = null)
    {
        (inside, up) = (deeper, back ?? home);
        if (activity.CurrentFocus is { } typing)
            ((Android.Views.InputMethods.InputMethodManager)activity.GetSystemService(Android.Content.Context.InputMethodService)!).HideSoftInputFromWindow(typing.WindowToken, 0);
        body.RemoveAllViews();
        scroll.ScrollTo(0, 0);
        if (deeper) Ui.Button(body, Say.It("‹ Back"), 16, Ui.Raised, 48, () => Back());
    }

    void List()
    {
        home = List;
        Clear(false);
        Ui.Text(body, 24, Ui.Ink, Say.With($"Upkeep: {Car.Title}"), true).SetPadding(0, 0, 0, activity.Dp(12));
        Ui.Button(body, Say.It("Switch car"), 16, Ui.Raised, 48, () => CarStore.Ask(activity));
        if (Car.Foreign) { Ui.Text(body, 16, Ui.Soft, Say.It("The upkeep of somebody else's car is not kept.")); return; }
        var (states, km, entries) = Read(b => (b.States(ServiceBook.Today), b.MileageOn(ServiceBook.Today), b.Entries.ToList()));
        Card(km is { } k ? k.Estimated ? Say.With($"About {Rounded(k.Km).ToString("N0", Say.Culture)} km") : $"{k.Km.ToString("N0", Say.Culture)} km" : Say.It("Mileage not known"),
            Say.It("Tap to enter the odometer reading. If the car can send it, a recording fills it in by itself."), Ui.Ink, EditMileage);
        Ui.Button(body, Say.It("Write down a repair"), 18, Ui.Blue, 56, () => Write(null));
        foreach (var (need, title, color) in new[] { (Need.Now, Say.It("⚠ Do now"), Ui.Critical), (Need.Soon, Say.It("Soon"), Ui.Mark), (Need.Unknown, Say.It("Fill in"), Ui.Blue), (Need.Fine, Say.It("In order"), Ui.Soft), (Need.Off, Say.It("Not watched"), Ui.Soft) })
        {
            var some = states.Where(s => s.Need == need).ToList();
            if (some.Count == 0) continue;
            Heading($"{title} ({some.Count})");
            foreach (var s in some) Card(s.Care.Title, s.Text, color, () => Detail(s.Care.Id));
            if (need == Need.Unknown) Worn();
        }
        if (states.All(s => s.Need != Need.Unknown)) Worn();
        Ui.Button(body, Say.It("Add another thing to watch"), 16, Ui.Raised, 52, () => EditCare(null));
        Heading(Say.It("What was done to the car"));
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, () => List());
        Ui.Button(body, Say.It("Send the whole service book"), 16, Ui.Raised, 52, () =>
        {
            Change(_ => { });
            activity.Send(ServiceBook.CopyName(activity, Car));
        });
    }

    /// <summary>Parts that wear are many and none is urgent, so the list shows them as one card.</summary>
    void Worn()
    {
        var count = Read(b => b.States(ServiceBook.Today)).Count(s => s.Need == Need.Look);
        if (count > 0) Card(Say.With($"Check at the garage ({count})"), Say.It("Parts that wear with time. Tap to see the list for the mechanic."), Ui.Mark, Look);
    }

    void Look()
    {
        home = Look;
        Clear(true, List);
        Ui.Text(body, 24, Ui.Ink, Say.It("Check at the garage"), true);
        Ui.Text(body, 15, Ui.Soft, Say.It("It does not mean they are bad. Either they have served their time, or it is not known when they were changed.")).SetPadding(0, activity.Dp(6), 0, activity.Dp(6));
        foreach (var area in Read(b => b.States(ServiceBook.Today)).Where(s => s.Need == Need.Look).GroupBy(s => s.Care.Area))
        {
            Heading(Say.It(area.Key));
            foreach (var s in area) Card(s.Care.Title, $"{s.Text} {s.Care.ShownNote}".Trim(), Ui.Mark, () => Detail(s.Care.Id));
        }
    }

    static double Rounded(double km) => Math.Round(km / 10) * 10;

    void Heading(string text) => Ui.Text(body, 18, Ui.Ink, text, true).SetPadding(0, activity.Dp(10), 0, activity.Dp(8));

    void Card(string title, string text, Color accent, Action click)
    {
        var card = Ui.CardIn(body);
        var row = new LinearLayout(activity);
        var stripe = new View(activity) { Background = Ui.Fill(activity, accent, 2) };
        row.AddView(stripe, new LinearLayout.LayoutParams(activity.Dp(4), ViewGroup.LayoutParams.MatchParent) { RightMargin = activity.Dp(12) });
        var texts = Ui.Column(activity);
        Ui.Text(texts, 18, Ui.Ink, title, true);
        Ui.Text(texts, 15, Ui.Soft, text);
        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        card.AddView(row);
        card.Clickable = card.Focusable = true;
        card.Click += (_, _) => click();
    }

    void Record(Entry e, Action after)
    {
        var name = e.Care == "" ? Say.It("Repair") : Read(b => b.Cares.FirstOrDefault(c => c.Id == e.Care)?.Title) ?? Say.It("Upkeep");
        var when = (e.Checked ? Say.It("Checked on ") : "") + Maintenance.Show(e.Date) + (e.Km is { } km ? $", {km.ToString("N0", Say.Culture)} km" : "");
        Card(e.Care == "" ? Maintenance.Shown(e) : name, e.Care == "" || e.Text == "" ? when : $"{when}\n{Maintenance.Shown(e)}", Ui.Soft, () =>
            new AlertDialog.Builder(activity).SetTitle(name)!.SetMessage($"{when}\n{Maintenance.Shown(e)}")!
                .SetPositiveButton(Say.It("Close"), (_, _) => { })!
                .SetNegativeButton(Say.It("Delete the entry"), (_, _) => { Change(b => b.Entries.Remove(e)); after(); })!.Show());
    }

    void Detail(string id)
    {
        Clear(true);
        var (state, entries) = Read(b => (b.StateOf(b.Cares.First(c => c.Id == id), ServiceBook.Today), b.Entries.Where(e => e.Care == id).ToList()));
        var care = state.Care;
        Ui.Text(body, 24, Ui.Ink, care.Title, true);
        Ui.Text(body, 17, Ui.Ink, state.Text).SetPadding(0, activity.Dp(6), 0, 0);
        var every = string.Join(Say.It(" or "), new[] { care.Km is { } km ? $"{km.ToString("N0", Say.Culture)} km" : null, care.Months is { } m ? Months(m) : null }.OfType<string>());
        Ui.Text(body, 15, Ui.Soft, ((every == "" || care.Wears ? "" : Say.With($"Watched every {every}. ")) + care.ShownNote).Trim()).SetPadding(0, activity.Dp(6), 0, activity.Dp(14));
        if (id == Maintenance.Tyres)
            foreach (var kind in new[] { Maintenance.Winter, Maintenance.Summer, Maintenance.AllYear }) Ui.Button(body, Say.With($"Fitted: {Say.It(kind)}"), 18, Ui.Blue, 56, () => Write(care, kind));
        else Ui.Button(body, care.Wears ? Say.It("Changed, write it down") : Say.It("Done, write it down"), 18, Ui.Go, 56, () => Write(care));
        if (care.Wears) Ui.Button(body, Say.It("Checked, it is fine"), 18, Ui.Blue, 56, () => Write(care, looked: true));
        if (id is not (Maintenance.Tyres or Maintenance.Battery)) Ui.Button(body, care.Wears ? Say.It("Change the usual life") : Say.It("Change the interval"), 16, Ui.Raised, 52, () => EditCare(care));
        Ui.Button(body, care.Watched ? Say.It("Stop watching") : Say.It("Watch again"), 16, Ui.Raised, 52, () => { Replace(care, care with { Watched = !care.Watched }); home(); });
        if (entries.Count > 0) Heading(Say.It("Written down"));
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, () => Detail(id));
    }

    static string Months(int m) => m % 12 != 0 ? m == 1 ? Say.It("month^after") : Say.With($"{m} months^after") : m == 12 ? Say.It("year^after") : Say.With($"{m / 12} years^after");

    void Replace(Care old, Care now) => Change(b => b.Cares[b.Cares.FindIndex(c => c.Id == old.Id)] = now);

    /// <summary>A care that was done, or a one-off repair when there is none.</summary>
    void Write(Care? care, string tyres = "", bool looked = false)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care is null ? Say.It("Write down a repair") : tyres == "" ? care.Title : Say.With($"Fitting {Say.It(tyres)} tyres"), true).SetPadding(0, 0, 0, activity.Dp(12));
        var day = ServiceBook.Today;
        Button date = null!;
        date = Ui.Button(body, Day(), 18, Ui.Raised, 56, () =>
        {
            var pick = new DatePickerDialog(activity, (_, e) => { day = DateOnly.FromDateTime(e.Date); date.Text = Day(); }, day.Year, day.Month - 1, day.Day);
            pick.DatePicker.MaxDate = Java.Lang.JavaSystem.CurrentTimeMillis();
            pick.Show();
        });
        string Day() => Say.With($"When: {day.ToString(Say.It("d MMM yyyy"), Say.Culture)}");
        var known = Read(b => b.MileageOn(ServiceBook.Today));
        var guess = known is { Estimated: true } g ? Say.With($"About {Rounded(g.Km).ToString("N0", Say.Culture)} km today. Leave it empty if you do not know.") : Say.It("If you do not know, delete it.");
        var km = Input(Say.With($"Mileage at that time. {guess}"), known is { Estimated: false } k ? $"{k.Km:0}" : "", true);
        var suggested = km.Text;
        var text = Input(care is null ? Say.It("What was repaired, where and for how much") : Say.It("Note: brand, garage, price"), "", false);
        Ui.Button(body, Say.It("Save"), 20, Ui.Go, 60, () =>
        {
            if (care is null && string.IsNullOrWhiteSpace(text.Text)) { activity.Message(Say.It("Write what was repaired.")); return; }
            var typed = double.TryParse(km.Text, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
            // The offered number belongs to today, not to an earlier day.
            if (day != ServiceBook.Today && km.Text == suggested && suggested != "") { activity.Message(Say.It("For an earlier date rewrite the mileage too, or delete it.")); return; }
            var note = string.Join(". ", new[] { tyres, text.Text!.Trim() }.Where(t => t != ""));
            var wrong = false;
            var entered = typed;
            if (typed is null && day == ServiceBook.Today && known is { Estimated: true } estimate)
                (entered, note) = (Rounded(estimate.Km), note == "" ? Maintenance.Estimate : $"{note}. {Maintenance.Estimate}");
            Change(b =>
            {
                // An untouched estimate is no reading of the odometer.
                if (typed is { } reading && km.Text != suggested && !b.SetMileage(day, reading)) { wrong = true; return; }
                b.Entries.Add(new(care?.Id ?? "", Maintenance.Iso(day), entered, note, looked));
                if (care?.Id == Maintenance.Plugs) b.Misfires = null;
                if (care?.Id == Maintenance.Battery) b.StartVolts = null;
            });
            if (wrong) { activity.Message(Say.It("This mileage does not agree with what is written down for another day.")); return; }
            home();
        });
    }

    void EditMileage()
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, Say.It("Odometer today"), true).SetPadding(0, 0, 0, activity.Dp(12));
        var km = Input(Say.It("Kilometres"), "", true);
        Ui.Button(body, Say.It("Save"), 20, Ui.Go, 60, () =>
        {
            var right = false;
            if (double.TryParse(km.Text, CultureInfo.InvariantCulture, out var v)) Change(b => right = b.SetMileage(ServiceBook.Today, v));
            if (right) List(); else activity.Message(Say.It("Enter a whole number from the odometer, not less than the last one written down."));
        });
    }

    void EditCare(Care? care)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care?.Title ?? Say.It("What else to watch"), true).SetPadding(0, 0, 0, activity.Dp(12));
        var name = care is null ? Input(Say.It("Name"), "", false) : null;
        var km = Input(Say.It("Every how many kilometres (optional)"), care?.Km?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        var months = Input(Say.It("Every how many months (optional)"), care?.Months?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        Ui.Button(body, Say.It("Save"), 20, Ui.Go, 60, () =>
        {
            int? Number(EditText from) => int.TryParse(from.Text, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
            var (k, m) = (Number(km), Number(months));
            if (m > 600) m = 600;
            if (name is not null && string.IsNullOrWhiteSpace(name.Text) || k is null && m is null) { activity.Message(Say.It("Fill in the name and at least the kilometres or the months.")); return; }
            if (care is not null) Replace(care, care with { Km = k, Months = m });
            else Change(b => b.Cares.Add(new($"own_{DateTime.Now:yyyyMMddHHmmss}", name!.Text!.Trim(), k, m, "")));
            home();
        });
    }

    EditText Input(string label, string value, bool number)
    {
        Ui.Text(body, 15, Ui.Soft, label);
        var input = new EditText(activity) { Text = value, TextSize = 19 };
        input.SetTextColor(Ui.Ink);
        input.InputType = number ? Android.Text.InputTypes.ClassNumber
            : Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagMultiLine | Android.Text.InputTypes.TextFlagCapSentences;
        if (number) input.SetFilters([new Android.Text.InputFilterLengthFilter(7)]);
        body.AddView(input, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = activity.Dp(12) });
        return input;
    }
}
