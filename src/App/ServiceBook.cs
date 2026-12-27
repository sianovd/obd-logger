using System.Globalization;
using Android.App.Job;
using Android.Content;

namespace ObdLogger.App;

/// <summary>Keeps a service book of each car and says when something is due.</summary>
static class ServiceBook
{
    public const string OpenExtra = "service-book";
    const string Channel = "service-book", Place = "place";
    static readonly Lock Gate = new();
    static readonly Dictionary<string, Maintenance> books = [];

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    static string File(CarProfile car) => "service-book" + CarStore.Suffix(car);
    static string PathIn(Context c, CarProfile car) => Former.PathOf(c.FilesDir!.AbsolutePath, File(car) + ".json");

    public static T Read<T>(Context c, CarProfile car, Func<Maintenance, T> read) { lock (Gate) return read(Load(c, car)); }

    public static void Change(Context c, CarProfile car, Action<Maintenance> change)
    {
        lock (Gate)
        {
            var book = Load(c, car);
            change(book);
            var json = Save(c, car, book);
            // The visible copy is a convenience; the shared folder may not be allowed yet.
            try { new Downloads(c).WriteInfo(CopyName(c, car), json); } catch (Exception) { }
        }
    }

    static string Save(Context c, CarProfile car, Maintenance book)
    {
        var json = book.ToJson().ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var path = Path.Combine(c.FilesDir!.AbsolutePath, File(car) + ".json");
        // A write cut short must not take the whole book with it.
        System.IO.File.WriteAllText(path + ".new", json);
        System.IO.File.Move(path + ".new", path, true);
        return json;
    }

    /// <summary>After a new installation Android hides the older copy, so each installation names its own.</summary>
    public static string CopyName(Context c, CarProfile car)
    {
        var settings = RecordingService.Settings(c);
        if (settings.GetString("care_copy" + CarStore.Suffix(car), null) is { } known) return known;
        var name = $"{File(car)}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
        settings.Edit()!.PutString("care_copy" + CarStore.Suffix(car), name)!.Apply();
        return name;
    }

    // A book that cannot be read is not replaced by an empty one: the error is shown and the file stays.
    static Maintenance Load(Context c, CarProfile car)
    {
        if (books.TryGetValue(car.Id, out var known)) return known;
        var path = PathIn(c, car);
        if (!System.IO.File.Exists(path)) return books[car.Id] = Maintenance.New(car);
        var book = Maintenance.FromJson(car, System.IO.File.ReadAllText(path));
        // One found under its former name is written under the present one; the former file stays where it is.
        if (Path.GetFileName(path) != File(car) + ".json") Save(c, car, book);
        return books[car.Id] = book;
    }

    /// <summary>The shown car and those the owner already wrote something about; the rest stays quiet.</summary>
    static List<CarProfile> Kept(Context c) =>
        [.. Profiles.Cars.Where(car => !car.Foreign && (car == CarStore.Current(c) || System.IO.File.Exists(PathIn(c, car))))];

    public static void RememberPlace(Context c, double latitude, double longitude) => RecordingService.Settings(c).Edit()!
        .PutString(Place, string.Create(CultureInfo.InvariantCulture, $"{latitude:0.0};{longitude:0.0}"))!.Apply();

    /// <summary>Asks for the forecast at most once a day and tells the owner what is due.</summary>
    public static async Task CheckAsync(Context c)
    {
        var today = Today;
        var place = RecordingService.Settings(c).GetString(Place, null)?.Split(';').Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        var cars = Kept(c);
        if (place is not null && cars.Any(car => Read(c, car, b => b.Forecast?.Day != today)) && await PhoneWeather.WeekAheadAsync(place[0], place[1]) is { } mean)
            foreach (var car in cars) Change(c, car, b => b.Forecast = (today, mean));
        // While driving it can wait for the end of the recording.
        if (RecordingService.Running) return;
        for (var i = 0; i < cars.Count; i++)
        {
            List<CareState> news = [];
            Change(c, cars[i], b => news = b.ToTell(today));
            if (news.Count > 0) Tell(c, cars[i], 2 + i, news);
        }
    }

    static void Tell(Context c, CarProfile car, int number, List<CareState> news)
    {
        var manager = (NotificationManager)c.GetSystemService(Context.NotificationService)!;
        var channel = RecordingService.ChannelId(manager, Channel);
        manager.CreateNotificationChannel(new NotificationChannel(channel, Say.It("Car upkeep"), NotificationImportance.Default));
        var open = PendingIntent.GetActivity(c, number, new Intent(c, typeof(MainActivity)).PutExtra(OpenExtra, car.Id), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var text = string.Join('\n', news.Select(s => $"{s.Care.Title}: {s.Text}"));
        manager.Notify(number, new Notification.Builder(c, channel).SetContentTitle(news.Count == 1 ? $"{car.Title}: {news[0].Care.Title}" : Say.With($"{car.Title}, to deal with: {news.Count}"))!
            .SetContentText(news.Count == 1 ? news[0].Text : string.Join(", ", news.Select(s => s.Care.Title)))!
            .SetStyle(new Notification.BigTextStyle().BigText(text))!.SetSmallIcon(Android.Resource.Drawable.StatSysWarning)!
            .SetContentIntent(open)!.SetAutoCancel(true)!.Build());
    }

    /// <summary>Once a day, also after the device was restarted.</summary>
    public static void Schedule(Context c)
    {
        var jobs = (JobScheduler)c.GetSystemService(Context.JobSchedulerService)!;
        if (jobs.GetPendingJob(1) is not null) return;
        jobs.Schedule(new JobInfo.Builder(1, new ComponentName(c, Java.Lang.Class.FromType(typeof(DailyCheck))))
            .SetPeriodic((long)TimeSpan.FromDays(1).TotalMilliseconds)!.SetPersisted(true)!.Build()!);
    }
}

[Service(Permission = "android.permission.BIND_JOB_SERVICE", Exported = true)]
public sealed class DailyCheck : JobService
{
    public override bool OnStartJob(JobParameters? parameters)
    {
        _ = Task.Run(async () =>
        {
            try { await ServiceBook.CheckAsync(ApplicationContext!); }
            catch (Exception) { }
            finally { JobFinished(parameters, false); }
        });
        return true;
    }

    public override bool OnStopJob(JobParameters? parameters) => false;
}
