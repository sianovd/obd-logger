using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ObdLogger.Desktop;

/// <summary>One row of the table: a value, or the heading of a group.</summary>
public sealed class ValueRow(string name, CarValue? value) : INotifyPropertyChanged
{
    public CarValue? Value => value;
    public string Name => name;
    public string State { get; private set; } = "";
    public string Decision { get; private set; } = "";
    public Brush Fill { get; private set; } = Brushes.Transparent;
    public Brush Color => value is null ? Ui.Blue : Ui.Ink;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Set(string state, string decision, Brush fill)
    {
        if (state == State && decision == Decision) return;
        (State, Decision, Fill) = (state, decision, fill);
        PropertyChanged?.Invoke(this, new(null));
    }

    /// <summary>What a reader for the blind says.</summary>
    public override string ToString() => value is null ? name : $"{name}, {State}, {Decision}";
}

/// <summary>The table of every value the car should have: whether it can be read and whether it is recorded.</summary>
sealed class ValuesPage : IPage
{
    static string[] Filters => [Say.It("All"), Say.It("Read"), Say.It("Available, not read"), Say.It("Not available"), Say.It("Not tried")];
    static readonly DataTemplate Row = (DataTemplate)XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Grid Margin="4,3">
            <Grid.ColumnDefinitions><ColumnDefinition Width="3*" /><ColumnDefinition Width="2*" /><ColumnDefinition Width="100" /></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Name}" Foreground="{Binding Color}" FontSize="15" TextWrapping="Wrap" VerticalAlignment="Center" />
            <TextBlock Grid.Column="1" Text="{Binding State}" Foreground="#A6A6A6" FontSize="14" TextWrapping="Wrap" Margin="12,0" VerticalAlignment="Center" />
            <Border Grid.Column="2" Background="{Binding Fill}" CornerRadius="12" Height="26">
              <TextBlock Text="{Binding Decision}" Foreground="#EFEFEF" FontSize="13" HorizontalAlignment="Center" VerticalAlignment="Center" />
            </Border>
          </Grid>
        </DataTemplate>
        """);

    readonly MainWindow window;
    readonly Library library;
    readonly Session session;
    readonly TextBlock title, counts, step, hint;
    readonly ProgressBar progress;
    readonly Button check;
    readonly TextBox search;
    readonly ListBox list;
    CarProfile car = null!;
    IReadOnlyDictionary<string, Checked> results = null!;
    Dictionary<string, bool> decisions = null!;
    int filter;

    public FrameworkElement View { get; }

    public ValuesPage(MainWindow window)
    {
        (this.window, library, session) = (window, window.Library, window.Session);
        var page = new DockPanel { Margin = new(24, 20, 24, 20) };
        View = page;
        var head = new StackPanel();
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        title = Ui.Text(head, 24, Ui.Ink, bold: true);
        counts = Ui.Text(head, 15, Ui.Soft, below: 10);
        check = Ui.Button(head, "", Ui.Press, () => { if (session.Running) session.Stop(); else window.Start(true); });
        check.HorizontalAlignment = HorizontalAlignment.Left;
        step = Ui.Text(head, 15, Ui.Ink, below: 8);
        progress = new ProgressBar { Height = 6, Margin = new(0, 0, 0, 10) };
        head.Children.Add(progress);
        Ui.Choices(head, Filters, 0, i => { filter = i; Fill(); });
        hint = Ui.Text(head, 13, Ui.Soft, Say.It("Search by name:"), below: 4);
        search = new TextBox { Width = 340, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 10), FontSize = 15 };
        System.Windows.Automation.AutomationProperties.SetName(search, Say.It("Search for a value"));
        search.TextChanged += (_, _) => Fill();
        head.Children.Add(search);
        list = new ListBox { ItemTemplate = Row, HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new(0), Background = Ui.CardFill };
        // The system rows are twice as high as the text needs.
        var slim = new Style(typeof(ListBoxItem), (Style?)Application.Current.TryFindResource(typeof(ListBoxItem)));
        slim.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 2, 8, 2)));
        slim.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        slim.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        list.ItemContainerStyle = slim;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.PreviewMouseLeftButtonUp += (_, e) => { if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) Toggle(); };
        list.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Toggle(); e.Handled = true; } };
        page.Children.Add(list);
    }

    public void Reload()
    {
        car = library.Car;
        title.Text = Say.With($"Values: {car.Title}");
        results = library.Results(car);
        decisions = library.Decisions(car);
        Fill();
        Refresh();
    }

    public void Refresh()
    {
        var now = session.Checking ? session.Check : null;
        check.Content = now is not null ? Say.It("Stop the check") : results.Count > 0 ? Say.It("Find out again what the car can do") : Say.It("Find out what the car can do");
        check.IsEnabled = !session.Running || now is not null;
        progress.Show(now is not null);
        if (now is not null)
        {
            (progress.Maximum, progress.Value) = (now.Total, now.Done);
            step.Text = now.Done == 0 ? $"{now.Step}. {(session.Problem.Length > 0 ? session.Problem : session.Trying)}".Trim() : Say.With($"{now.Step}: {now.Done} of {now.Total}");
        }
        else step.Text = session.Running ? Say.It("The check cannot run during a recording.") : session.Problem.Length > 0 ? session.Problem
            : results.Count > 0 ? Say.It("Click a value to decide whether it is read while driving.") : Say.It("Plug the adapter in, switch the ignition on and leave the engine off and the car standing. Nothing is written to the car.");
        if (session.Running && now is null) Draw();
    }

    bool Reads(CarValue v) => Choice.Wanted(v, decisions) && Of(v) is not (Ability.No or Ability.NoAnswer or Ability.RawOnly);
    Ability Of(CarValue v) => results.GetValueOrDefault(v.Id)?.Ability ?? Ability.Untried;

    void Fill()
    {
        if (car is null) return;
        var rows = new List<ValueRow>();
        string? group = null;
        foreach (var v in car.Values)
        {
            var ability = Of(v);
            var fits = filter switch
            {
                1 => Reads(v),
                2 => ability is Ability.Yes or Ability.RawOnly && !Reads(v),
                3 => ability is Ability.No or Ability.NoAnswer,
                4 => v.Safe && ability == Ability.Untried,
                _ => true,
            };
            if (!fits || Say.Culture.CompareInfo.IndexOf(v.Title, search.Text.Trim(), System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) < 0) continue;
            if (v.Group != group) rows.Add(new(Say.It(group = v.Group), null));
            rows.Add(new(v.Title, v));
        }
        list.ItemsSource = rows;
        Draw();
        hint.Text = rows.Count == 0 ? Say.It("Search by name: there is nothing like that here.") : Say.It("Search by name:");
        var safe = car.Values.Where(v => v.Safe).ToList();
        counts.Text = results.Count == 0
            ? Say.With($"{car.Values.Count} values are known. Which of them your car has is not known yet.")
            : Say.With($"The car has {safe.Count(v => Of(v) is Ability.Yes or Ability.RawOnly)}, lacks {safe.Count(v => Of(v) is Ability.No or Ability.NoAnswer)}, {safe.Count(Reads)} are read, {car.Values.Count - safe.Count} are left out for safety.");
    }

    void Draw()
    {
        foreach (var row in (List<ValueRow>)list.ItemsSource)
        {
            if (row.Value is not { } v) continue;
            var able = v.Safe && v.HasNumber && Of(v) is Ability.Yes or Ability.Untried && v.Safe && v.HasNumber;
            row.Set(State(v), !able ? "–" : Reads(v) ? Say.It("✓ Read") : Say.It("Skip"), !able ? Brushes.Transparent : Reads(v) ? Ui.Go : Ui.Raised);
        }
    }

    void Toggle()
    {
        if ((list.SelectedItem as ValueRow)?.Value is not { } v) return;
        if (v.Id == CarProfile.EngineSpeed) { Ui.Tell(Say.It("Engine speed is always read, the recording depends on it.")); return; }
        if (v.Private) { Ui.Tell(Say.It("The immobilizer and the numbers of the car are never read.")); return; }
        if (!v.Safe) { Ui.Tell(Say.It("If the adapter lost the beginning of this request, the rest could be a command that changes something in the car. That is why it is not sent.")); return; }
        if (Of(v) is Ability.No or Ability.NoAnswer) { Ui.Tell(Say.It("The car did not give this value.")); return; }
        if (!v.HasNumber || Of(v) == Ability.RawOnly) { Ui.Tell(Say.It("The car returned something, but it cannot be translated to a number.")); return; }
        decisions[v.Id] = !Choice.Wanted(v, decisions);
        library.Decide(car, v.Id, decisions[v.Id]);
        Draw();
        if (session.Running) step.Text = Say.It("The change applies from the next recording.");
    }

    string State(CarValue v)
    {
        if (v.Private) return Say.It("Never read, private");
        if (!v.Safe) return Say.It("Not read, for safety");
        // While recording, the table is alive.
        if (session.Running && (v.IsMain || v.HasNumber) && session.Latest is { } p && p.Latest.TryGetValue(v.RecordedAs, out var live)) return Say.With($"Available: {v.Show(live)}");
        var r = results.GetValueOrDefault(v.Id);
        return r?.Ability switch
        {
            Ability.Yes => Say.With($"Available: {v.Show(r.Value!.Value)}"),
            Ability.RawOnly => Say.It("Available, meaning unknown"),
            Ability.No => Say.It("Not available"),
            Ability.NoAnswer => Say.It("No answer"),
            _ => Say.It("Not tried"),
        };
    }
}
