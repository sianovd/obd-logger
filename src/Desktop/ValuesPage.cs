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
    static readonly string[] Filters = ["Všechny", "Čtu", "Umí, nečtu", "Neumí", "Nezkoušeno"];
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
        hint = Ui.Text(head, 13, Ui.Soft, "Hledat podle názvu:", below: 4);
        search = new TextBox { Width = 340, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 10), FontSize = 15 };
        System.Windows.Automation.AutomationProperties.SetName(search, "Hledat hodnotu");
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
        title.Text = $"Hodnoty: {car.Name}";
        results = library.Results(car);
        decisions = library.Decisions(car);
        Fill();
        Refresh();
    }

    public void Refresh()
    {
        var now = session.Checking ? session.Check : null;
        check.Content = now is not null ? "Zastavit zjišťování" : results.Count > 0 ? "Zjistit znovu, co auto umí" : "Zjistit, co auto umí";
        check.IsEnabled = !session.Running || now is not null;
        progress.Show(now is not null);
        if (now is not null)
        {
            (progress.Maximum, progress.Value) = (now.Total, now.Done);
            step.Text = now.Done == 0 ? $"{now.Step}. {(session.Problem.Length > 0 ? session.Problem : session.Trying)}".Trim() : $"{now.Step}: {now.Done} z {now.Total}";
        }
        else step.Text = session.Running ? "Během záznamu zjišťovat nejde." : session.Problem.Length > 0 ? session.Problem
            : results.Count > 0 ? "Klepnutím na hodnotu rozhodneš, jestli se má při jízdě číst." : "Zastrč adaptér, zapni zapalování a nech motor i auto stát. Nic se do auta nezapisuje.";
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
            if (!fits || Ui.Czech.CompareInfo.IndexOf(v.Name, search.Text.Trim(), System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) < 0) continue;
            if (v.Group != group) rows.Add(new(group = v.Group, null));
            rows.Add(new(v.Name, v));
        }
        list.ItemsSource = rows;
        Draw();
        hint.Text = rows.Count == 0 ? "Hledat podle názvu: nic takového tu není." : "Hledat podle názvu:";
        var safe = car.Values.Where(v => v.Safe).ToList();
        counts.Text = results.Count == 0
            ? $"Znám {car.Values.Count} hodnot. Které z nich tvoje auto umí, zatím nevím."
            : $"Auto umí {safe.Count(v => Of(v) is Ability.Yes or Ability.RawOnly)}, neumí {safe.Count(v => Of(v) is Ability.No or Ability.NoAnswer)}, čtu {safe.Count(Reads)}, z bezpečnosti nečtu {car.Values.Count - safe.Count}.";
    }

    void Draw()
    {
        foreach (var row in (List<ValueRow>)list.ItemsSource)
        {
            if (row.Value is not { } v) continue;
            var able = v.Safe && v.HasNumber && Of(v) is Ability.Yes or Ability.Untried && v.Safe && v.HasNumber;
            row.Set(State(v), !able ? "–" : Reads(v) ? "✓ Číst" : "Vynechat", !able ? Brushes.Transparent : Reads(v) ? Ui.Go : Ui.Raised);
        }
    }

    void Toggle()
    {
        if ((list.SelectedItem as ValueRow)?.Value is not { } v) return;
        if (v.Id == CarProfile.EngineSpeed) { Ui.Say("Otáčky čtu vždycky, záznam se podle nich řídí."); return; }
        if (v.Private) { Ui.Say("Imobilizér a čísla auta nečtu nikdy."); return; }
        if (!v.Safe) { Ui.Say("Kdyby se v adaptéru ztratil začátek tohoto dotazu, zbytek by mohl být příkaz ke změně v autě. Proto ho neposílám."); return; }
        if (Of(v) is Ability.No or Ability.NoAnswer) { Ui.Say("Tuhle hodnotu auto nedalo."); return; }
        if (!v.HasNumber || Of(v) == Ability.RawOnly) { Ui.Say("Auto něco vrátilo, ale neumím to přeložit na číslo."); return; }
        decisions[v.Id] = !Choice.Wanted(v, decisions);
        library.Decide(car, v.Id, decisions[v.Id]);
        Draw();
        if (session.Running) step.Text = "Změna platí od příštího záznamu.";
    }

    string State(CarValue v)
    {
        if (v.Private) return "Nečtu nikdy, soukromé";
        if (!v.Safe) return "Nečtu z bezpečnosti";
        // While recording, the table is alive.
        if (session.Running && (v.IsMain || v.HasNumber) && session.Latest is { } p && p.Latest.TryGetValue(v.RecordedAs, out var live)) return $"Umí: {v.Show(live)}";
        var r = results.GetValueOrDefault(v.Id);
        return r?.Ability switch
        {
            Ability.Yes => $"Umí: {v.Show(r.Value!.Value)}",
            Ability.RawOnly => "Umí, ale nevím, co znamená",
            Ability.No => "Neumí",
            Ability.NoAnswer => "Neodpovědělo",
            _ => "Nezkoušeno",
        };
    }
}
