using Android.Content;

namespace ObdLogger.App;

/// <summary>Which car the screens show, how each is recognized, and where its data are.</summary>
static class CarStore
{
    const string Chosen = "car", Print = "print_", Drive = "drive_", Troubles = "troubles_", Vacuum = "vacuum_";
    /// <summary>The application began with this one, so its files keep their old names.</summary>
    const string First = "car-dacia";

    static ISharedPreferences Settings(Context c) => RecordingService.Settings(c);

    public static CarProfile Current(Context c) => Profiles.Find(Settings(c).GetString(Chosen, null)) ?? Profiles.Find(First)!;

    /// <summary>What a file or a setting of this car has at the end of its name.</summary>
    public static string Suffix(CarProfile car) => car.Id == First ? "" : "-" + car.Id;

    /// <summary>Chosen by hand: the next control unit that talks this car's way is taken for it.</summary>
    public static void Choose(Context c, CarProfile car) =>
        Settings(c).Edit()!.PutString(Chosen, car.Id)!.Remove(Print + car.Id)!.Apply();

    public static void Show(Context c, CarProfile car) => Settings(c).Edit()!.PutString(Chosen, car.Id)!.Apply();

    public static void Met(Context c, CarProfile car, string print)
    {
        var edit = Settings(c).Edit()!;
        // A strange car does not become the one that is expected tomorrow.
        if (!car.Foreign) edit.PutString(Chosen, car.Id)!.PutString(Print + car.Id, print);
        edit.Apply();
    }

    public static Garage Garage(Context c)
    {
        var settings = Settings(c);
        var prints = Profiles.Cars.Select(car => (car.Id, Print: settings.GetString(Print + car.Id, null))).Where(p => p.Print is not null).ToDictionary(p => p.Id, p => p.Print!);
        return new(Profiles.Cars, Current(c), prints, car => ValueStore.Choice(c, car)) { KnownTroubles = car => settings.GetString(Troubles + car.Id, null)?.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            Vacuum = car => new(IdleVacuum.Read(settings.GetString(Vacuum + "petrol_" + car.Id, null)), IdleVacuum.Read(settings.GetString(Vacuum + "lpg_" + car.Id, null))) };
    }

    public static void RememberVacuum(Context c, CarProfile car, DriveSummary drive)
    {
        foreach (var (fuel, now) in new[] { ("petrol_", drive.Vacuum.Petrol), ("lpg_", drive.Vacuum.Gas) })
            if (now is { } value)
                Settings(c).Edit()!.PutString(Vacuum + fuel + car.Id, IdleVacuum.Write(IdleVacuum.Read(Settings(c).GetString(Vacuum + fuel + car.Id, null)), value))!.Apply();
    }

    public static void RememberTroubles(Context c, CarProfile car, IReadOnlyCollection<string> troubles) =>
        Settings(c).Edit()!.PutString(Troubles + car.Id, string.Join(' ', troubles))!.Apply();

    /// <summary>The list of recordings says whose they are without opening each of them.</summary>
    public static void RememberDrive(Context c, string recording, CarProfile car) => Settings(c).Edit()!.PutString(Drive + recording, car.Name)!.Apply();
    public static string? CarOf(Context c, string recording) =>
        Settings(c).GetString(Drive + recording, null) ?? (recording.StartsWith("dacia-") ? "Dacia Logan" : null);

    /// <summary>Lets the owner say which car it is.</summary>
    public static void Ask(MainActivity activity)
    {
        if (RecordingService.Running) { activity.Message(Say.It("The car can be changed once the recording ends.")); return; }
        new AlertDialog.Builder(activity).SetTitle(Say.It("Which car?"))!
            .SetItems(Profiles.Cars.Select(car => car.Foreign ? Say.With($"{car.Title} (records drives only)") : car.Title).ToArray(), (_, e) =>
            {
                Choose(activity, Profiles.Cars[e.Which]);
                activity.CarChanged();
            })!.Show();
    }
}
