using System.Globalization;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Saved recordings; one opens with its summary and charts.</summary>
sealed class RecordingsPage : IPage
{
    readonly MainActivity activity;
    readonly LinearLayout body;
    readonly ScrollView scroll;
    string? open;
    TextView? copied;
    public const string LastSent = "last_sent";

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
        Ui.Text(body, 24, Ui.Ink, Say.It("Recordings"), true);
        Ui.Text(body, 15, Ui.Soft, Say.It("They are saved in the folder Download/Dacia.")).SetPadding(0, 0, 0, activity.Dp(12));
        var place = Ui.CardIn(body);
        if (Flash.Chosen(activity))
        {
            Ui.Text(place, 18, Ui.Ink, Say.With($"Also copying to the flash drive: {Flash.Name(activity)}"), true);
            copied = Ui.Text(place, 15, Ui.Soft, Flash.State);
            copied.SetPadding(0, 0, 0, activity.Dp(10));
            Ui.Button(place, Say.It("Choose another flash drive"), 16, Ui.Raised, 48, activity.ChooseFlash);
            Ui.Button(place, Say.It("Stop copying"), 16, Ui.Raised, 48, () => { Flash.Choose(activity, null, null); Reload(); });
        }
        else
        {
            copied = null;
            Ui.Text(place, 15, Ui.Soft, Say.It("Plug a flash drive into USB and every drive is copied to it by itself. Then just connect it to a computer.")).SetPadding(0, 0, 0, activity.Dp(10));
            Ui.Button(place, Say.It("Save to a flash drive too"), 17, Ui.Blue, 52, activity.ChooseFlash);
        }
        var files = new Downloads(activity);
        var recordings = files.List().Where(r => r.Name != RecordingService.Current).ToList();
        var notes = files.LooseNotes();
        if (recordings.Count + notes.Count == 0) Ui.Text(body, 16, Ui.Soft, Say.It("There is none yet. The first one comes with the first drive."));
        if (recordings.Count > 0)
        {
            Ui.Button(body, Say.With($"Send all drives ({recordings.Count})"), 18, Ui.Blue, 56, () => activity.SendAll(null, recordings[0].Name));
            var sent = RecordingService.Settings(activity).GetString(LastSent, null);
            if (recordings.FindIndex(r => r.Name == sent) is > 0 and var fresh) Ui.Button(body, Say.With($"Send only new ones ({fresh})"), 16, Ui.Raised, 48, () => activity.SendAll(sent, recordings[0].Name));
        }
        foreach (var r in recordings) Item($"{TimeOf(r.Name)}", Say.With($"{(CarStore.CarOf(activity, r.Name) is { } car ? $"{Say.It(car)}, " : "")}{(r.Bytes / 1e6).ToString("0.0", Say.Culture)} MB. Tap to open the summary and charts."), () => Show(r.Name));
        foreach (var n in notes) Item(n.Text.Length > 60 ? n.Text[..60] + "…" : n.Text, Say.It("A note outside a drive. Tap to send it."), () => activity.Send(n.Name));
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
        Ui.Button(body, Say.It("‹ Back to the list"), 16, Ui.Raised, 48, () => Back());
        Ui.Text(body, 24, Ui.Ink, TimeOf(name), true).SetPadding(0, 0, 0, activity.Dp(12));
        Ui.Button(body, Say.It("Send the recording"), 18, Ui.Blue, 56, () => activity.Send(name));
        var waiting = Ui.Text(body, 16, Ui.Soft, Say.It("Loading…"));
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
        catch (Exception e) { waiting.Text = Say.With($"The recording cannot be read: {e.Message}"); return; }
        if (open != name) return;
        if (read is not { } found) { waiting.Text = Say.It("The recording is gone."); return; }
        body.RemoveView(waiting);
        var card = Ui.CardIn(body);
        Ui.Text(card, 18, Ui.Ink, Say.It("Summary of the drive"), true);
        var lines = Ui.Text(card, 16, Ui.Ink, string.Join('\n', found.Summary.Lines()));
        lines.SetLineSpacing(0, 1.25f);
        lines.SetPadding(0, activity.Dp(6), 0, 0);
        var charts = new ChartStack(body);
        charts.Show(found.History, 0, found.History.End);
    }

    static string TimeOf(string name) =>
        DateTime.TryParseExact(name[(name.IndexOf('-') + 1)..], "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToString(Say.It("d MMM yyyy H:mm"), Say.Culture) : name;
}
