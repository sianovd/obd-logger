using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace ObdLogger.Desktop;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        const string Elsewhere = "OBD_LOGGER_FOLDER";
        var folder = Former.Names(Elsewhere).Prepend(Elsewhere).Select(Environment.GetEnvironmentVariable).FirstOrDefault(f => f is { Length: > 0 })
            ?? Former.PathOf(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Car recordings");
        // Whoever keeps the library under its Czech name reads Czech, in an English Windows too.
        if (Former.Names("Car recordings").Contains(Path.GetFileName(folder))) Say.Use("cs");

        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = Say.Culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(Say.Culture.IetfLanguageTag)));
        var application = new Application { ThemeMode = ThemeMode.Dark };
        application.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = application.MainWindow is { IsLoaded: true };
            if (e.Handled) Ui.Tell(Say.With($"Something went wrong: {e.Exception.Message}"));
        };

        // Two windows would overwrite each other's service book.
        FileStream mine;
        Library library;
        try
        {
            Directory.CreateDirectory(folder);
            mine = new FileStream(Path.Combine(folder, "running.tmp"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Say.With($"The application is already open, or the folder {folder} cannot be written to."), MainWindow.Name);
            return;
        }
        using (mine)
        {
            try { library = new Library(folder); }
            catch (Exception e) { MessageBox.Show(Say.With($"The settings in the folder {folder} cannot be read: {e.Message}"), MainWindow.Name); return; }
            var window = new MainWindow(library);
#if DEBUG
            if (args.Contains("--simulate")) window.Simulate(Tests.FakeCar.Moving().Connect);
#endif
            // Files dropped on the icon of the application.
            var files = args.Where(a => !a.StartsWith("--")).ToList();
            if (files.Count > 0) window.Loaded += (_, _) => window.Import(files);
            application.Run(window);
        }
    }
}
