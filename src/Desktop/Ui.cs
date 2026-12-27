using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace ObdLogger.Desktop;

/// <summary>One of the pages.</summary>
interface IPage
{
    FrameworkElement View { get; }
    /// <summary>Called a few times a second while the page is shown.</summary>
    void Refresh();
    /// <summary>Called when the page is opened and when a recording or a check begins or ends.</summary>
    void Reload();
}

/// <summary>Colours and the few building blocks all pages share; the same look as on the phone.</summary>
static class Ui
{
    public static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    public static readonly SolidColorBrush Page = Brush("#0B0B0B"), CardFill = Brush("#191919"), Raised = Brush("#303030"), Ink = Brush("#EFEFEF"),
        Soft = Brush("#A6A6A6"), Grid = Brush("#303030"), Blue = Brush("#338CED"), Orange = Brush("#E76624"), Critical = Brush("#DC3C3D"),
        Go = Brush("#1F7A3D"), Halt = Brush("#B3261E"), Mark = Brush("#FBB315"), Press = Brush("#1F66B8");

    static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    /// <summary>A flat rounded button; the system one ignores its own colour under the mouse.</summary>
    static readonly ControlTemplate Flat = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Edge" SnapsToDevicePixels="True" Background="{TemplateBinding Background}" CornerRadius="10" Padding="{TemplateBinding Padding}" BorderThickness="2" BorderBrush="Transparent">
            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Edge" Property="Opacity" Value="0.85" /></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Edge" Property="BorderBrush" Value="#EFEFEF" /></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Edge" Property="Opacity" Value="0.4" /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static TextBlock Text(Panel parent, double size, Brush color, string text = "", bool bold = false, double below = 0)
    {
        var view = new TextBlock { FontSize = size, Foreground = color, Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, below) };
        if (bold) view.FontWeight = FontWeights.SemiBold;
        parent.Children.Add(view);
        return view;
    }

    public static StackPanel CardIn(Panel parent)
    {
        var inside = new StackPanel();
        parent.Children.Add(new Border { Background = CardFill, CornerRadius = new(12), Padding = new(16, 12, 16, 12), Margin = new(0, 0, 0, 12), Child = inside });
        return inside;
    }

    public static Button Button(Panel parent, object content, Brush color, Action click, double size = 15, double height = 40)
    {
        var button = new Button
        {
            Content = content, FontSize = size, Foreground = Ink, Background = color, MinHeight = height, Padding = new(16, 4, 16, 4), Margin = new(0, 0, 10, 10),
            Template = Flat, Cursor = System.Windows.Input.Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, FocusVisualStyle = null,
        };
        button.Click += (_, _) => click();
        parent.Children.Add(button);
        return button;
    }

    /// <summary>A card that is one big button.</summary>
    public static Button Item(Panel parent, string title, string text, Brush? stripe, Action click)
    {
        var words = new StackPanel();
        Text(words, 16, Ink, title, true);
        if (text != "") Text(words, 14, Soft, text);
        FrameworkElement content = words;
        if (stripe is not null)
        {
            var row = new DockPanel();
            var edge = new Border { Width = 4, Background = stripe, CornerRadius = new(2), Margin = new(0, 0, 12, 0) };
            DockPanel.SetDock(edge, Dock.Left);
            row.Children.Add(edge);
            row.Children.Add(words);
            content = row;
        }
        var button = Button(parent, content, CardFill, click);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new(14, 10, 14, 10);
        button.Margin = new(0, 0, 0, 8);
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    public static WrapPanel Row(Panel parent)
    {
        var row = new WrapPanel();
        parent.Children.Add(row);
        return row;
    }

    /// <summary>A row of choices of which one holds.</summary>
    public static Action<int> Choices(Panel parent, string[] names, int chosen, Action<int> pick)
    {
        var row = Row(parent);
        var all = new List<Button>();
        void Show(int now) { for (var i = 0; i < all.Count; i++) all[i].Background = i == now ? Press : Raised; }
        for (var i = 0; i < names.Length; i++)
        {
            var at = i;
            all.Add(Button(row, names[i], Raised, () => { Show(at); pick(at); }, 14, 34));
        }
        Show(chosen);
        return Show;
    }

    public static (ScrollViewer Scroll, StackPanel Body) Scrolled(double width = 1000)
    {
        var body = new StackPanel { Margin = new(24, 20, 24, 20), MaxWidth = width, HorizontalAlignment = HorizontalAlignment.Stretch };
        return (new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }, body);
    }

    public static void Show(this UIElement view, bool yes) => view.Visibility = yes ? Visibility.Visible : Visibility.Collapsed;

    public static void Say(string text) => MessageBox.Show(Application.Current.MainWindow, text, MainWindow.Name, MessageBoxButton.OK, MessageBoxImage.Information);
    public static bool Ask(string text) => MessageBox.Show(Application.Current.MainWindow, text, MainWindow.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

    /// <summary>The title bar belongs to Windows, which leaves it white unless asked.</summary>
    public static void DarkTitle(Window window) => window.SourceInitialized += (_, _) =>
    {
        var yes = 1;
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle, 20, ref yes, 4);
    };

    /// <summary>One of a few things, or null.</summary>
    public static int? Pick(string title, IEnumerable<string> names)
    {
        var body = new StackPanel { Margin = new(20) };
        var window = new Window
        {
            Title = title, Owner = Application.Current.MainWindow, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height, Width = 440,
            ResizeMode = ResizeMode.NoResize, Background = Page, Content = body, ShowInTaskbar = false,
        };
        DarkTitle(window);
        Text(body, 18, Ink, title, true, 12);
        int? chosen = null;
        foreach (var (i, name) in names.Index()) Item(body, name, "", null, () => { chosen = i; window.Close(); });
        window.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) window.Close(); };
        window.ShowDialog();
        return chosen;
    }
}
