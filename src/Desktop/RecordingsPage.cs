using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace ObdLogger.Desktop;

/// <summary>Saved recordings; one opens with its summary, fault codes, notes and charts.</summary>
sealed class RecordingsPage : IPage
{
    readonly MainWindow window;
    readonly Library library;
    readonly StackPanel body;
    readonly ScrollViewer scroll;
    string? open;

    public FrameworkElement View => scroll;

    public RecordingsPage(MainWindow window)
    {
        (this.window, library) = (window, window.Library);
        (scroll, body) = Ui.Scrolled(1600);
    }

    public void Refresh() { }
    public void Reload() { if (open is null) List(); }

    public void List()
    {
        open = null;
        body.Children.Clear();
        scroll.ScrollToTop();
        Ui.Text(body, 24, Ui.Ink, Say.It("Recordings"), true);
        Ui.Text(body, 15, Ui.Soft, Say.It("Files from the phone, radio or flash drive can also be dragged anywhere into the window."), below: 10);
        var row = Ui.Row(body);
        Ui.Button(row, Say.It("Load files"), Ui.Press, () =>
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Title = Say.It("Files of the application OBD Logger"), Multiselect = true, Filter = Say.It("Files of the application|*.zip;*.csv;*.json|All files|*.*") };
            if (pick.ShowDialog(window) == true) window.Import(pick.FileNames);
        });
        Ui.Button(row, Say.It("Load a whole folder"), Ui.Raised, () =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = Say.It("The folder Dacia from the phone, radio or flash drive") };
            if (pick.ShowDialog(window) == true) window.Import([pick.FolderName]);
        });
        Ui.Button(row, Say.It("Show the saved files"), Ui.Raised, () => Explore($"\"{library.Drives}\""));
        var recordings = library.Recordings().Where(r => r.Name != window.Session.Current).ToList();
        var notes = library.Notes(null);
        if (recordings.Count + notes.Count == 0) Ui.Text(body, 16, Ui.Soft, Say.It("There is none here yet."));
        var whole = new StackPanel();
        body.Children.Add(whole);
        var rows = new StackPanel();
        body.Children.Add(rows);
        foreach (var r in recordings) Row(rows, r, null);
        _ = Compare(recordings, whole, rows);
        if (notes.Count > 0) Ui.Text(body, 18, Ui.Ink, Say.It("Notes outside drives"), true, 8);
        foreach (var n in notes) Ui.Text(Ui.CardIn(body), 15, Ui.Ink, n);
    }

    void Row(Panel rows, SavedRecording r, DriveFacts? facts)
    {
        var strange = facts?.Alerts.Count > 0 ? $"\n⚠ {string.Join(", ", facts.Alerts.Select(a => a.Title))}" : "";
        Ui.Item(rows, facts is { At: null } ? Say.With($"The radio did not have the right time ({TimeOf(r.Name)})") : facts?.At?.ToString(Say.It("d MMM yyyy H:mm"), Say.Culture) ?? TimeOf(r.Name),
            $"{(r.Car is { } car ? $"{Say.It(car)}, " : "")}{facts?.Line() ?? $"{(r.Bytes / 1e6).ToString("0.0", Say.Culture)} MB"}{strange}", strange == "" ? null : Ui.Mark, () => Show(r));
    }

    /// <summary>Puts all drives side by side: what is strange in several of them, and each in one line.</summary>
    async Task Compare(List<SavedRecording> recordings, StackPanel whole, StackPanel rows)
    {
        if (recordings.Count == 0) return;
        var waiting = Ui.Text(whole, 15, Ui.Soft, Say.It("Comparing the drives…"), below: 10);
        var all = await Task.Run(() => recordings.AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Max(1, Environment.ProcessorCount / 2)).Select(r =>
        {
            // One damaged file must not hide the others.
            try { return (Recording: r, Facts: (DriveFacts?)library.Facts(r)); }
            catch (Exception) { return (Recording: r, Facts: null); }
        }).ToList());
        // Meanwhile another page of this tab may have been opened.
        if (open is not null || !body.Children.Contains(whole)) return;
        whole.Children.Remove(waiting);
        foreach (var car in all.Where(x => x.Facts is not null).GroupBy(x => x.Recording.Car))
        {
            if (car.Key is null && car.All(x => x.Facts!.Running == TimeSpan.Zero)) continue;
            var card = Ui.CardIn(whole);
            Ui.Text(card, 18, Ui.Ink, Say.With($"Over all drives{(car.Key is { } name ? $": {Say.It(name)}" : "")}"), true, 6);
            Ui.Text(card, 16, Ui.Ink, string.Join('\n', DriveOverview.Lines(car.Select(x => x.Facts!)))).LineHeight = 25;
        }
        rows.Children.Clear();
        foreach (var (r, facts) in all.OrderByDescending(x => x.Facts?.At ?? Library.TimeOf(x.Recording.Name))) Row(rows, r, facts);
    }

    static void Explore(string what) => Process.Start(new ProcessStartInfo("explorer.exe", what))?.Dispose();

    async void Show(SavedRecording r)
    {
        open = r.Name;
        body.Children.Clear();
        scroll.ScrollToTop();
        var row = Ui.Row(body);
        Ui.Button(row, Say.It("‹ Back to the list"), Ui.Raised, List);
        Ui.Button(row, Say.It("Show the file"), Ui.Raised, () => Explore($"/select,\"{library.PathOf(r.Name)}\""));
        Ui.Text(body, 24, Ui.Ink, $"{TimeOf(r.Name)}{(r.Car is { } c ? $", {Say.It(c)}" : "")}", true, 12);
        var waiting = Ui.Text(body, 16, Ui.Soft, Say.It("Loading…"));
        ((History History, DriveSummary Summary) Drive, JsonNode? Info, List<string> Notes) read;
        try
        {
            read = await Task.Run(() =>
            {
                using var file = new StreamReader(library.PathOf(r.Name));
                return (History.FromCsv(file), library.Info(r.Name), library.Notes(r.Name));
            });
        }
        catch (Exception e) { waiting.Text = Say.With($"The recording cannot be read: {e.Message}"); return; }
        // Meanwhile another one may have been opened.
        if (open != r.Name || !body.Children.Contains(waiting)) return;
        body.Children.Remove(waiting);

        var card = Ui.CardIn(body);
        Ui.Text(card, 18, Ui.Ink, Say.It("Summary of the drive"), true, 6);
        List<string> lines = read.Drive.Summary.Saved(read.Info) ?? read.Drive.Summary.Lines();
        // Drives recorded before the warnings came get them now.
        foreach (var a in read.Drive.Summary.Alerts.All.Where(a => !lines.Any(l => l.Contains(a.Title)))) lines.Insert(Math.Min(1, lines.Count), $"⚠ {a.Title}. {a.Text}");
        // The first versions kept no summary of the codes.
        if (!lines.Any(l => l.Contains(Say.It("fault"), StringComparison.OrdinalIgnoreCase)) && Codes(read.Info) is { } codes) lines.Add(codes);
        if (read.Info?["weather"]?["temperature_C"] is JsonValue t) lines.Add(Say.With($"It was {((double)t).ToString("0.#", Say.Culture)} °C outside."));
        Ui.Text(card, 16, Ui.Ink, string.Join('\n', lines)).LineHeight = 25;
        if (read.Notes.Count > 0)
        {
            var notes = Ui.CardIn(body);
            Ui.Text(notes, 18, Ui.Ink, Say.It("Your notes"), true, 6);
            foreach (var n in read.Notes) Ui.Text(notes, 15, Ui.Ink, n, below: 6);
        }
        new ChartStack(body, Profiles.Cars.FirstOrDefault(p => p.Name == r.Car) ?? library.Car, false).Show(read.Drive.History, 0, read.Drive.History.End);
    }

    static string? Codes(JsonNode? info) => (info?["state_at_end"] ?? info?["state_at_start"])?["codes_stored"]?["codes"] is not JsonArray codes ? null
        : codes.Count == 0 ? Say.It("No stored fault.") : Say.With($"Stored faults: {string.Join(", ", codes.Select(c => (string?)c))}.");

    static string TimeOf(string name) => Library.TimeOf(name)?.ToString(Say.It("d MMM yyyy H:mm"), Say.Culture) ?? name;
}
