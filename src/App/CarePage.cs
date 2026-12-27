using System.Globalization;
using Android.Graphics;
using Android.Views;

namespace ObdLogger.App;

/// <summary>What the car needs, what was done to it, and a form for writing it down.</summary>
sealed class CarePage : IPage
{
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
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
        if (deeper) Ui.Button(body, "‹ Zpět", 16, Ui.Raised, 48, () => Back());
    }

    void List()
    {
        home = List;
        Clear(false);
        Ui.Text(body, 24, Ui.Ink, $"Údržba: {Car.Name}", true).SetPadding(0, 0, 0, activity.Dp(12));
        Ui.Button(body, "Přepnout auto", 16, Ui.Raised, 48, () => CarStore.Ask(activity));
        if (Car.Foreign) { Ui.Text(body, 16, Ui.Soft, "U cizího auta údržbu nehlídám."); return; }
        var (states, km, entries) = Read(b => (b.States(ServiceBook.Today), b.MileageOn(ServiceBook.Today), b.Entries.ToList()));
        Card(km is { } k ? k.Estimated ? $"Asi {Rounded(k.Km).ToString("N0", Czech)} km" : $"{k.Km.ToString("N0", Czech)} km" : "Nevím, kolik má najeto",
            "Klepnutím zapíšeš stav z tachometru. Když ho auto umí poslat, doplní se při záznamu sám.", Ui.Ink, EditMileage);
        Ui.Button(body, "Zapsat opravu", 18, Ui.Blue, 56, () => Write(null));
        foreach (var (need, title, color) in new[] { (Need.Now, "⚠ Řešit teď", Ui.Critical), (Need.Soon, "Brzy", Ui.Mark), (Need.Unknown, "Doplnit", Ui.Blue), (Need.Fine, "V pořádku", Ui.Soft), (Need.Off, "Nehlídám", Ui.Soft) })
        {
            var some = states.Where(s => s.Need == need).ToList();
            if (some.Count == 0) continue;
            Heading($"{title} ({some.Count})");
            foreach (var s in some) Card(s.Care.Name, s.Text, color, () => Detail(s.Care.Id));
            if (need == Need.Unknown) Worn();
        }
        if (states.All(s => s.Need != Need.Unknown)) Worn();
        Ui.Button(body, "Přidat další věc k hlídání", 16, Ui.Raised, 52, () => EditCare(null));
        Heading("Co se na autě dělalo");
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, () => List());
        Ui.Button(body, "Poslat celou údržbu", 16, Ui.Raised, 52, () =>
        {
            Change(_ => { });
            activity.Send(ServiceBook.CopyName(activity, Car));
        });
    }

    /// <summary>Parts that wear are many and none is urgent, so the list shows them as one card.</summary>
    void Worn()
    {
        var count = Read(b => b.States(ServiceBook.Today)).Count(s => s.Need == Need.Look);
        if (count > 0) Card($"Zkontrolovat při servisu ({count})", "Díly, které se časem opotřebují. Klepni a uvidíš seznam pro mechanika.", Ui.Mark, Look);
    }

    void Look()
    {
        home = Look;
        Clear(true, List);
        Ui.Text(body, 24, Ui.Ink, "Zkontrolovat při servisu", true);
        Ui.Text(body, 15, Ui.Soft, "Neznamená to, že jsou vadné. Buď už mají odslouženo, nebo nevím, kdy se měnily.").SetPadding(0, activity.Dp(6), 0, activity.Dp(6));
        foreach (var area in Read(b => b.States(ServiceBook.Today)).Where(s => s.Need == Need.Look).GroupBy(s => s.Care.Area))
        {
            Heading(area.Key);
            foreach (var s in area) Card(s.Care.Name, $"{s.Text} {s.Care.Note}".Trim(), Ui.Mark, () => Detail(s.Care.Id));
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
        var name = e.Care == "" ? "Oprava" : Read(b => b.Cares.FirstOrDefault(c => c.Id == e.Care)?.Name) ?? "Údržba";
        var when = (e.Checked ? "Zkontrolováno " : "") + Maintenance.Show(e.Date) + (e.Km is { } km ? $", {km.ToString("N0", Czech)} km" : "");
        Card(e.Care == "" ? e.Text : name, e.Care == "" || e.Text == "" ? when : $"{when}\n{e.Text}", Ui.Soft, () =>
            new AlertDialog.Builder(activity).SetTitle(name)!.SetMessage($"{when}\n{e.Text}")!
                .SetPositiveButton("Zavřít", (_, _) => { })!
                .SetNegativeButton("Smazat zápis", (_, _) => { Change(b => b.Entries.Remove(e)); after(); })!.Show());
    }

    void Detail(string id)
    {
        Clear(true);
        var (state, entries) = Read(b => (b.StateOf(b.Cares.First(c => c.Id == id), ServiceBook.Today), b.Entries.Where(e => e.Care == id).ToList()));
        var care = state.Care;
        Ui.Text(body, 24, Ui.Ink, care.Name, true);
        Ui.Text(body, 17, Ui.Ink, state.Text).SetPadding(0, activity.Dp(6), 0, 0);
        var every = string.Join(" nebo ", new[] { care.Km is { } km ? $"{km.ToString("N0", Czech)} km" : null, care.Months is { } m ? Months(m) : null }.OfType<string>());
        Ui.Text(body, 15, Ui.Soft, ((every == "" || care.Wears ? "" : $"Hlídám po {every}. ") + care.Note).Trim()).SetPadding(0, activity.Dp(6), 0, activity.Dp(14));
        if (id == Maintenance.Tyres)
            foreach (var kind in new[] { Maintenance.Winter, Maintenance.Summer, Maintenance.AllYear }) Ui.Button(body, $"Mám {kind}", 18, Ui.Blue, 56, () => Write(care, kind));
        else Ui.Button(body, care.Wears ? "Vyměněno, zapsat" : "Hotovo, zapsat", 18, Ui.Go, 56, () => Write(care));
        if (care.Wears) Ui.Button(body, "Zkontrolováno, je v pořádku", 18, Ui.Blue, 56, () => Write(care, looked: true));
        if (id is not (Maintenance.Tyres or Maintenance.Battery)) Ui.Button(body, care.Wears ? "Změnit obvyklou výdrž" : "Změnit interval", 16, Ui.Raised, 52, () => EditCare(care));
        Ui.Button(body, care.Watched ? "Nehlídat" : "Zase hlídat", 16, Ui.Raised, 52, () => { Replace(care, care with { Watched = !care.Watched }); home(); });
        if (entries.Count > 0) Heading("Zapsáno");
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, () => Detail(id));
    }

    static string Months(int m) => m % 12 != 0 ? m == 1 ? "měsíci" : $"{m} měsících" : m == 12 ? "roce" : $"{m / 12} letech";

    void Replace(Care old, Care now) => Change(b => b.Cares[b.Cares.FindIndex(c => c.Id == old.Id)] = now);

    /// <summary>A care that was done, or a one-off repair when there is none.</summary>
    void Write(Care? care, string tyres = "", bool looked = false)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care is null ? "Zapsat opravu" : tyres == "" ? care.Name : $"Mám {tyres} pneumatiky", true).SetPadding(0, 0, 0, activity.Dp(12));
        var day = ServiceBook.Today;
        Button date = null!;
        date = Ui.Button(body, Day(), 18, Ui.Raised, 56, () =>
        {
            var pick = new DatePickerDialog(activity, (_, e) => { day = DateOnly.FromDateTime(e.Date); date.Text = Day(); }, day.Year, day.Month - 1, day.Day);
            pick.DatePicker.MaxDate = Java.Lang.JavaSystem.CurrentTimeMillis();
            pick.Show();
        });
        string Day() => $"Kdy: {day.ToString("d. M. yyyy", Czech)}";
        var known = Read(b => b.MileageOn(ServiceBook.Today));
        var guess = known is { Estimated: true } g ? $"Dnes asi {Rounded(g.Km).ToString("N0", Czech)} km. Když nevíš, nech prázdné." : "Když nevíš, smaž to.";
        var km = Input($"Kolik měl najeto. {guess}", known is { Estimated: false } k ? $"{k.Km:0}" : "", true);
        var suggested = km.Text;
        var text = Input(care is null ? "Co se opravovalo, kde a za kolik" : "Poznámka: značka, servis, cena", "", false);
        Ui.Button(body, "Uložit", 20, Ui.Go, 60, () =>
        {
            if (care is null && string.IsNullOrWhiteSpace(text.Text)) { activity.Message("Napiš, co se opravovalo."); return; }
            var typed = double.TryParse(km.Text, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
            // The offered number belongs to today, not to an earlier day.
            if (day != ServiceBook.Today && km.Text == suggested && suggested != "") { activity.Message("Pro starší datum přepiš i kilometry, nebo je smaž."); return; }
            var note = string.Join(". ", new[] { tyres, text.Text!.Trim() }.Where(t => t != ""));
            var wrong = false;
            var entered = typed;
            if (typed is null && day == ServiceBook.Today && known is { Estimated: true } estimate)
                (entered, note) = (Rounded(estimate.Km), note == "" ? "Kilometry jsou odhad." : $"{note}. Kilometry jsou odhad.");
            Change(b =>
            {
                // An untouched estimate is no reading of the odometer.
                if (typed is { } reading && km.Text != suggested && !b.SetMileage(day, reading)) { wrong = true; return; }
                b.Entries.Add(new(care?.Id ?? "", Maintenance.Iso(day), entered, note, looked));
                if (care?.Id == Maintenance.Plugs) b.Misfires = null;
                if (care?.Id == Maintenance.Battery) b.StartVolts = null;
            });
            if (wrong) { activity.Message("Tyhle kilometry nesedí s tím, co už mám zapsané k jinému dni."); return; }
            home();
        });
    }

    void EditMileage()
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, "Stav tachometru dnes", true).SetPadding(0, 0, 0, activity.Dp(12));
        var km = Input("Kilometry", "", true);
        Ui.Button(body, "Uložit", 20, Ui.Go, 60, () =>
        {
            var right = false;
            if (double.TryParse(km.Text, CultureInfo.InvariantCulture, out var v)) Change(b => right = b.SetMileage(ServiceBook.Today, v));
            if (right) List(); else activity.Message("Zadej celé číslo z tachometru, ne menší než poslední zapsané.");
        });
    }

    void EditCare(Care? care)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care?.Name ?? "Co ještě hlídat", true).SetPadding(0, 0, 0, activity.Dp(12));
        var name = care is null ? Input("Název", "", false) : null;
        var km = Input("Po kolika kilometrech (nemusí být)", care?.Km?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        var months = Input("Po kolika měsících (nemusí být)", care?.Months?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        Ui.Button(body, "Uložit", 20, Ui.Go, 60, () =>
        {
            int? Number(EditText from) => int.TryParse(from.Text, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
            var (k, m) = (Number(km), Number(months));
            if (m > 600) m = 600;
            if (name is not null && string.IsNullOrWhiteSpace(name.Text) || k is null && m is null) { activity.Message("Vyplň název a aspoň kilometry, nebo měsíce."); return; }
            if (care is not null) Replace(care, care with { Km = k, Months = m });
            else Change(b => b.Cares.Add(new($"vlastni_{DateTime.Now:yyyyMMddHHmmss}", name!.Text!.Trim(), k, m, "")));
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
