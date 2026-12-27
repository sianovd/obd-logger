using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace ObdLogger.Desktop;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = Ui.Czech;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("cs-CZ")));
        var application = new Application { ThemeMode = ThemeMode.Dark };
        application.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = application.MainWindow is { IsLoaded: true };
            if (e.Handled) Ui.Say($"Něco se nepovedlo: {e.Exception.Message}");
        };

        var folder = Environment.GetEnvironmentVariable("DACIA_SLOZKA") is { Length: > 0 } other ? other
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), MainWindow.Name);
        // Two windows would overwrite each other's service book.
        FileStream mine;
        Library library;
        try
        {
            Directory.CreateDirectory(folder);
            mine = new FileStream(Path.Combine(folder, "bezi.tmp"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Aplikace už je otevřená, nebo nejde zapisovat do složky {folder}.", MainWindow.Name);
            return;
        }
        using (mine)
        {
            try { library = new Library(folder); }
            catch (Exception e) { MessageBox.Show($"Nastavení ve složce {folder} nejde načíst: {e.Message}", MainWindow.Name); return; }
            var window = new MainWindow(library);
#if DEBUG
            if (args.Contains("--simulace")) window.Simulate(Tests.FakeCar.Moving().Connect);
#endif
            // Files dropped on the icon of the application.
            var files = args.Where(a => !a.StartsWith("--")).ToList();
            if (files.Count > 0) window.Loaded += (_, _) => window.Import(files);
            application.Run(window);
        }
    }
}
