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
        if (deeper) Ui.Button(body, "‹ Zpět", Ui.Raised, back ?? home).HorizontalAlignment = HorizontalAlignment.Left;
    }

    void Heading(string text) => Ui.Text(body, 18, Ui.Ink, text, true, 8).Margin = new(0, 12, 0, 8);

    void List()
    {
        home = List;
        Clear(false);
        Ui.Text(body, 24, Ui.Ink, $"Údržba: {Car.Name}", true, 12);
        if (Car.Foreign) { Ui.Text(body, 16, Ui.Soft, "U cizího auta údržbu nehlídám."); return; }
        List<CareState> states;
        (double Km, bool Estimated)? km;
        List<Entry> entries;
        try { (states, km, entries) = Read(b => (b.States(Library.Today), b.MileageOn(Library.Today), b.Entries.ToList())); }
        catch (Exception e) { Ui.Text(body, 16, Ui.Ink, $"Údržbu nejde načíst: {e.Message}\nSoubor: {library.BookFile(Car)}"); return; }
        Ui.Item(body, km is { } k ? k.Estimated ? $"Asi {Rounded(k.Km).ToString("N0", Ui.Czech)} km" : $"{k.Km.ToString("N0", Ui.Czech)} km" : "Nevím, kolik má najeto",
            "Klepnutím zapíšeš stav z tachometru. Když ho auto umí poslat, doplní se při záznamu sám.", Ui.Ink, EditMileage);
        var row = Ui.Row(body);
        Ui.Button(row, "Zapsat opravu", Ui.Press, () => Write(null));
        Ui.Button(row, "Přidat další věc k hlídání", Ui.Raised, () => EditCare(null));
        Ui.Button(row, "Uložit kopii údržby", Ui.Raised, Export);
        foreach (var (need, title, color) in new[] { (Need.Now, "⚠ Řešit teď", Ui.Critical), (Need.Soon, "Brzy", Ui.Mark), (Need.Unknown, "Doplnit", Ui.Blue), (Need.Look, "", Ui.Mark), (Need.Fine, "V pořádku", Ui.Soft), (Need.Off, "Nehlídám", Ui.Soft) })
        {
            var some = states.Where(s => s.Need == need).ToList();
            if (some.Count == 0) continue;
            // Parts that wear are many and none is urgent, so the list shows them as one card.
            if (need == Need.Look) { Ui.Item(body, $"Zkontrolovat při servisu ({some.Count})", "Díly, které se časem opotřebují. Klepni a uvidíš seznam pro mechanika.", color, Look); continue; }
            Heading($"{title} ({some.Count})");
            foreach (var s in some) Ui.Item(body, s.Care.Name, s.Text, color, () => Detail(s.Care.Id));
        }
        Heading("Co se na autě dělalo");
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, List);
    }

    void Export()
    {
        var pick = new Microsoft.Win32.SaveFileDialog { FileName = $"udrzba-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json", Filter = "Údržba|*.json" };
        if (pick.ShowDialog(window) != true) return;
        try { Change(_ => { }); File.Copy(library.BookFile(Car), pick.FileName, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Ui.Say($"Kopii se nepodařilo uložit: {e.Message}"); }
    }

    void Look()
    {
        home = Look;
        Clear(true, List);
        Ui.Text(body, 24, Ui.Ink, "Zkontrolovat při servisu", true);
        Ui.Text(body, 15, Ui.Soft, "Neznamená to, že jsou vadné. Buď už mají odslouženo, nebo nevím, kdy se měnily.", below: 6);
        foreach (var area in Read(b => b.States(Library.Today)).Where(s => s.Need == Need.Look).GroupBy(s => s.Care.Area))
        {
            Heading(area.Key);
            foreach (var s in area) Ui.Item(body, s.Care.Name, $"{s.Text} {s.Care.Note}".Trim(), Ui.Mark, () => Detail(s.Care.Id));
        }
    }

    static double Rounded(double km) => Math.Round(km / 10) * 10;

    void Record(Entry e, Action after)
    {
        var name = e.Care == "" ? "Oprava" : Read(b => b.Cares.FirstOrDefault(c => c.Id == e.Care)?.Name) ?? "Údržba";
        var when = (e.Checked ? "Zkontrolováno " : "") + Maintenance.Show(e.Date) + (e.Km is { } km ? $", {km.ToString("N0", Ui.Czech)} km" : "");
        Ui.Item(body, e.Care == "" ? e.Text : name, e.Care == "" || e.Text == "" ? when : $"{when}\n{e.Text}", Ui.Soft, () =>
        {
            if (!Ui.Ask($"{name}\n{when}\n{e.Text}\n\nChceš tenhle zápis smazat?")) return;
            Change(b => b.Entries.Remove(e));
            after();
        });
    }

    void Detail(string id)
    {
        Clear(true);
        var (state, entries) = Read(b => (b.StateOf(b.Cares.First(c => c.Id == id), Library.Today), b.Entries.Where(e => e.Care == id).ToList()));
        var care = state.Care;
        Ui.Text(body, 24, Ui.Ink, care.Name, true);
        Ui.Text(body, 17, Ui.Ink, state.Text, below: 6);
        var usual = Maintenance.Usual(care);
        Ui.Text(body, 15, Ui.Soft, ((usual == "" || care.Wears ? "" : $"Hlídám: {usual}. ") + care.Note).Trim(), below: 14);
        var row = Ui.Row(body);
        if (id == Maintenance.Tyres)
            foreach (var kind in new[] { Maintenance.Winter, Maintenance.Summer, Maintenance.AllYear }) Ui.Button(row, $"Mám {kind}", Ui.Press, () => Write(care, kind));
        else Ui.Button(row, care.Wears ? "Vyměněno, zapsat" : "Hotovo, zapsat", Ui.Go, () => Write(care));
        if (care.Wears) Ui.Button(row, "Zkontrolováno, je v pořádku", Ui.Press, () => Write(care, looked: true));
        if (id is not (Maintenance.Tyres or Maintenance.Battery)) Ui.Button(row, care.Wears ? "Změnit obvyklou výdrž" : "Změnit interval", Ui.Raised, () => EditCare(care));
        Ui.Button(row, care.Watched ? "Nehlídat" : "Zase hlídat", Ui.Raised, () => { Replace(care, care with { Watched = !care.Watched }); home(); });
        if (entries.Count > 0) Heading("Zapsáno");
        foreach (var e in entries.OrderByDescending(e => e.Date, StringComparer.Ordinal)) Record(e, () => Detail(id));
    }

    void Replace(Care old, Care now) => Change(b => b.Cares[b.Cares.FindIndex(c => c.Id == old.Id)] = now);

    /// <summary>A care that was done, or a one-off repair when there is none.</summary>
    void Write(Care? care, string tyres = "", bool looked = false)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care is null ? "Zapsat opravu" : tyres == "" ? care.Name : $"Mám {tyres} pneumatiky", true, 12);
        Ui.Text(body, 15, Ui.Soft, "Kdy", below: 4);
        var date = new DatePicker { SelectedDate = DateTime.Today, DisplayDateEnd = DateTime.Today, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 12), FontSize = 16 };
        body.Children.Add(date);
        var known = Read(b => b.MileageOn(Library.Today));
        var guess = known is { Estimated: true } g ? $"Dnes asi {Rounded(g.Km).ToString("N0", Ui.Czech)} km. Když nevíš, nech prázdné." : "Když nevíš, smaž to.";
        var suggested = known is { Estimated: false } k ? $"{k.Km:0}" : "";
        var km = Input($"Kolik měl najeto. {guess}", suggested, true);
        var text = Input(care is null ? "Co se opravovalo, kde a za kolik" : "Poznámka: značka, servis, cena", "", false);
        Save(() =>
        {
            if (care is null && string.IsNullOrWhiteSpace(text.Text)) { Ui.Say("Napiš, co se opravovalo."); return; }
            if (date.SelectedDate is not { } picked || picked > DateTime.Today) { Ui.Say("Vyber den, kdy to bylo."); return; }
            var day = DateOnly.FromDateTime(picked);
            if (!Number(km, out var typed)) { Ui.Say("Kilometry napiš jako celé číslo, nebo je smaž."); return; }
            // The offered number belongs to today, not to an earlier day.
            if (day != Library.Today && km.Text == suggested && suggested != "") { Ui.Say("Pro starší datum přepiš i kilometry, nebo je smaž."); return; }
            var note = string.Join(". ", new[] { tyres, text.Text.Trim() }.Where(t => t != ""));
            double? entered = typed;
            if (typed is null && day == Library.Today && known is { Estimated: true } estimate)
                (entered, note) = (Rounded(estimate.Km), note == "" ? "Kilometry jsou odhad." : $"{note}. Kilometry jsou odhad.");
            var wrong = false;
            Change(b =>
            {
                // An untouched estimate is no reading of the odometer.
                if (typed is { } reading && km.Text != suggested && !b.SetMileage(day, reading)) { wrong = true; return; }
                b.Entries.Add(new(care?.Id ?? "", Maintenance.Iso(day), entered, note, looked));
                if (care?.Id == Maintenance.Plugs) b.Misfires = null;
                if (care?.Id == Maintenance.Battery) b.StartVolts = null;
            });
            if (wrong) Ui.Say("Tyhle kilometry nesedí s tím, co už mám zapsané k jinému dni."); else home();
        });
    }

    void EditMileage()
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, "Stav tachometru dnes", true, 12);
        var km = Input("Kilometry", "", true);
        Save(() =>
        {
            var right = false;
            if (Number(km, out var v) && v is { } reading) Change(b => right = b.SetMileage(Library.Today, reading));
            if (right) List(); else Ui.Say("Zadej celé číslo z tachometru, ne menší než poslední zapsané.");
        });
    }

    void EditCare(Care? care)
    {
        Clear(true);
        Ui.Text(body, 24, Ui.Ink, care?.Name ?? "Co ještě hlídat", true, 12);
        var name = care is null ? Input("Název", "", false) : null;
        var km = Input("Po kolika kilometrech (nemusí být)", care?.Km?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        var months = Input("Po kolika měsících (nemusí být)", care?.Months?.ToString(CultureInfo.InvariantCulture) ?? "", true);
        Save(() =>
        {
            if (!Number(km, out var k) || !Number(months, out var m)) { Ui.Say("Kilometry a měsíce napiš jako celá čísla, nebo je smaž."); return; }
            (k, m) = (k == 0 ? null : k, m == 0 ? null : m > 600 ? 600 : m);
            if (name is not null && string.IsNullOrWhiteSpace(name.Text) || k is null && m is null) { Ui.Say("Vyplň název a aspoň kilometry, nebo měsíce."); return; }
            if (care is not null) Replace(care, care with { Km = k, Months = m });
            else Change(b => b.Cares.Add(new($"vlastni_{DateTime.Now:yyyyMMddHHmmss}", name!.Text.Trim(), k, m, "")));
            home();
        });
    }

    void Save(Action save)
    {
        var button = Ui.Button(body, "Uložit", Ui.Go, save, 18, 48);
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
