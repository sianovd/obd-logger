using System.Globalization;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Saved recordings; one opens with its summary and charts.</summary>
sealed class RecordingsPage : IPage
{
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    readonly MainActivity activity;
    readonly LinearLayout body;
    readonly ScrollView scroll;
    string? open;
    TextView? copied;
    public const string LastSent = "posledni_poslana";

    public View View => scroll;

    public RecordingsPage(MainActivity activity)
    {
        this.activity = activity;
        (scroll, body) = Ui.Scrolled(activity);
    }

    public void Refresh() { if (open is null && copied is { } c && c.Text != Flash.State) c.Text = Flash.State; }

    public void Reload() { if (open is null) List(); }

    /// <summary>From one recording back to the list; false when the list is already shown.</summary>
    public bool Back()
    {
        if (open is null) return false;
        open = null;
        List();
        return true;
    }

    void List()
    {
        body.RemoveAllViews();
        Ui.Text(body, 24, Ui.Ink, "Záznamy", true);
        Ui.Text(body, 15, Ui.Soft, "Jsou uložené ve složce Stažené (Download)/Dacia.").SetPadding(0, 0, 0, activity.Dp(12));
        var place = Ui.CardIn(body);
        if (Flash.Chosen(activity))
        {
            Ui.Text(place, 18, Ui.Ink, $"Kopíruji i na flashku: {Flash.Name(activity)}", true);
            copied = Ui.Text(place, 15, Ui.Soft, Flash.State);
            copied.SetPadding(0, 0, 0, activity.Dp(10));
            Ui.Button(place, "Vybrat jinou flashku", 16, Ui.Raised, 48, activity.ChooseFlash);
            Ui.Button(place, "Přestat kopírovat", 16, Ui.Raised, 48, () => { Flash.Choose(activity, null, null); Reload(); });
        }
        else
        {
            copied = null;
            Ui.Text(place, 15, Ui.Soft, "Zastrč flashku do USB a každá jízda se na ni sama zkopíruje. V počítači ji pak jen připojíš.").SetPadding(0, 0, 0, activity.Dp(10));
            Ui.Button(place, "Ukládat i na flashku", 17, Ui.Blue, 52, activity.ChooseFlash);
        }
        var files = new Downloads(activity);
        var recordings = files.List().Where(r => r.Name != RecordingService.Current).ToList();
        var notes = files.LooseNotes();
        if (recordings.Count + notes.Count == 0) Ui.Text(body, 16, Ui.Soft, "Zatím žádný nemáš. Vznikne po první jízdě.");
        if (recordings.Count > 0)
        {
            Ui.Button(body, $"Poslat všechny jízdy ({recordings.Count})", 18, Ui.Blue, 56, () => activity.SendAll(null, recordings[0].Name));
            var sent = RecordingService.Settings(activity).GetString(LastSent, null);
            if (recordings.FindIndex(r => r.Name == sent) is > 0 and var fresh) Ui.Button(body, $"Poslat jen nové ({fresh})", 16, Ui.Raised, 48, () => activity.SendAll(sent, recordings[0].Name));
        }
        foreach (var r in recordings) Item($"{TimeOf(r.Name)}", $"{(CarStore.CarOf(activity, r.Name) is { } car ? $"{car}, " : "")}{(r.Bytes / 1e6).ToString("0.0", Czech)} MB. Klepnutím otevřeš shrnutí a grafy.", () => Show(r.Name));
        foreach (var n in notes) Item(n.Text.Length > 60 ? n.Text[..60] + "…" : n.Text, "Poznámka mimo jízdu. Klepnutím ji pošleš.", () => activity.Send(n.Name));
    }

    void Item(string title, string text, Action click)
    {
        var card = Ui.CardIn(body);
        Ui.Text(card, 18, Ui.Ink, title, true);
        Ui.Text(card, 14, Ui.Soft, text);
        card.Clickable = card.Focusable = true;
        card.Click += (_, _) => click();
    }

    async void Show(string name)
    {
        open = name;
        body.RemoveAllViews();
        scroll.ScrollTo(0, 0);
        Ui.Button(body, "‹ Zpět na seznam", 16, Ui.Raised, 48, () => Back());
        Ui.Text(body, 24, Ui.Ink, TimeOf(name), true).SetPadding(0, 0, 0, activity.Dp(12));
        Ui.Button(body, "Poslat záznam", 18, Ui.Blue, 56, () => activity.Send(name));
        var waiting = Ui.Text(body, 16, Ui.Soft, "Načítám…");
        (History History, DriveSummary Summary)? read = null;
        try
        {
            var context = activity.ApplicationContext!;
            read = await Task.Run(() =>
            {
                using var file = new Downloads(context).OpenCsv(name);
                return file is null ? ((History, DriveSummary)?)null : History.FromCsv(file);
            });
        }
        catch (Exception e) { waiting.Text = $"Záznam nejde načíst: {e.Message}"; return; }
        if (open != name) return;
        if (read is not { } found) { waiting.Text = "Záznam už tu není."; return; }
        body.RemoveView(waiting);
        var card = Ui.CardIn(body);
        Ui.Text(card, 18, Ui.Ink, "Shrnutí jízdy", true);
        var lines = Ui.Text(card, 16, Ui.Ink, string.Join('\n', found.Summary.Lines()));
        lines.SetLineSpacing(0, 1.25f);
        lines.SetPadding(0, activity.Dp(6), 0, 0);
        var charts = new ChartStack(body);
        charts.Show(found.History, 0, found.History.End);
    }

    static string TimeOf(string name) =>
        DateTime.TryParseExact(name[(name.IndexOf('-') + 1)..], "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToString("d. M. yyyy H:mm", Czech) : name;
}
