using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>Something on the car that has to be looked after again and again.</summary>
/// <param name="MissingIsDue">An unknown last time counts as never done.</param>
/// <param name="Area">Set for a part that is changed when worn: where on the car it is. Km and Months are then its usual life, if one is known.</param>
public sealed record Care(string Id, string Name, int? Km, int? Months, string Note, bool MissingIsDue = false, bool Watched = true, string Area = "")
{
    public bool Wears => Area != "";
    /// <summary>The name in the language of the owner.</summary>
    public string Title => Say.It(Name);
    /// <summary>The note in the language of the owner. Every layer of the profile adds a line of its own.</summary>
    public string ShownNote => string.Join(' ', Note.Split('\n').Select(Say.It));
}

/// <summary>What was done and when; without a Care it is a one-off repair.</summary>
/// <param name="Date">A day, or only a month (2026-04) when the day is not known.</param>
/// <param name="Checked">A worn part was only looked at and found good, not changed.</param>
public sealed record Entry(string Care, string Date, double? Km, string Text, bool Checked = false);

/// <summary>Look: a part that wears and should be looked at when the car is at a garage.</summary>
public enum Need { Now, Soon, Unknown, Look, Fine, Off }

public sealed record CareState(Care Care, Need Need, string Text);

/// <summary>The owner's service book of one car: what is due by time, distance, weather and what the car itself
/// measured. What to look after and how often comes from the car's profile.</summary>
public sealed class Maintenance(CarProfile car)
{
    public const string Tyres = "tyres", Plugs = "spark_plugs", Battery = "battery";
    public const string Winter = "winter", Summer = "summer", AllYear = "all-season";
    /// <summary>Added to the text of an entry whose mileage nobody read from the odometer.</summary>
    public const string Estimate = "The mileage is an estimate.";
    /// <summary>A healthy battery stays above this while cranking.</summary>
    const double WeakStart = 9.6;
    /// <summary>A few misfires happen on every drive.</summary>
    const int ManyMisfires = 10;

    /// <summary>How long a look at a worn part is good for: the service grid of Haynes.</summary>
    const int LookKm = 20000, LookMonths = 12;

    public List<Care> Cares { get; private init; } = [];
    public List<Entry> Entries { get; private init; } = [];
    readonly SortedDictionary<DateOnly, double> mileage = [];
    readonly Dictionary<string, DateOnly> told = [];

    public double? StartVolts { get; set; }
    public int? Misfires { get; set; }
    /// <summary>Mean temperature forecast for the coming week.</summary>
    public (DateOnly Day, double Mean)? Forecast { get; set; }

    public static Maintenance New(CarProfile car)
    {
        var book = new Maintenance(car) { Cares = [.. car.Cares], Entries = [.. car.Entries] };
        foreach (var (day, km) in car.Mileage) book.SetMileage(day, km);
        return book;
    }

    /// <summary>False when it is less than an earlier known mileage, which cannot be right.</summary>
    public bool SetMileage(DateOnly day, double km)
    {
        if (mileage.Any(m => m.Key < day && m.Value > km || m.Key > day && m.Value < km)) return false;
        mileage[day] = km;
        return true;
    }

    /// <summary>The last known mileage, carried on at the usual pace when the car was driven without the application.</summary>
    public (double Km, bool Estimated)? MileageOn(DateOnly today)
    {
        if (mileage.Count == 0) return null;
        var (day, km) = mileage.Last();
        var first = mileage.First(m => m.Key >= day.AddYears(-2));
        var days = today.DayNumber - day.DayNumber;
        var span = day.DayNumber - first.Key.DayNumber;
        return days <= 0 || span < 30 ? (km, days > 0) : (km + (km - first.Value) / span * days, true);
    }

    public Entry? Last(string care) => Entries.Where(e => e.Care == care).OrderBy(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Km).LastOrDefault();

    public static DateOnly DayOf(string date) => DateOnly.ParseExact(date.Length == 7 ? date + "-01" : date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Show(string date) => DayOf(date).ToString(date.Length == 7 ? Say.It("MMM yyyy") : Say.It("d MMM yyyy"), Say.Culture);
    static string Km(double km) => $"{Math.Round(km).ToString("N0", Say.Culture)} km";

    public CareState StateOf(Care care, DateOnly today)
    {
        if (!care.Watched) return new(care, Need.Off, Say.It("Not watched."));
        if (care.Id == Tyres) return TyresOn(care, today);
        if (care.Wears) return Wear(care, today);
        var last = Last(care.Id);
        if (care.Id == Battery) return StartVolts < WeakStart
            ? new(care, Need.Now, Say.With($"At the last start it fell to {StartVolts.Value.ToString("0.0", Say.Culture)} V. Have it measured."))
            : new(care, Need.Fine, StartVolts is { } v ? Say.With($"At least {v.ToString("0.0", Say.Culture)} V at the last start.") : Say.It("Measured at a start with the recording on."));

        var state = Interval(care, last, today);
        if (care.Id == Plugs && Misfires >= ManyMisfires && state.Need != Need.Now)
            return new(care, Need.Soon, Say.With($"In the last drive the engine misfired {Misfires}×. Check the spark plugs, the leads and the coil. {state.Text}"));
        return state;
    }

    CareState Wear(Care care, DateOnly today)
    {
        if (Last(care.Id) is { } last)
        {
            var looked = last.Checked || care is { Km: null, Months: null };
            var state = Interval(looked ? care with { Km = LookKm, Months = LookMonths } : care, last, today);
            // Only a part whose change is on record can be announced; the rest waits for a visit to the garage.
            if (looked) return state with { Care = care, Need = state.Need == Need.Fine ? Need.Fine : Need.Look, Text = $"{(last.Checked ? Say.It("Checked") : Say.It("Changed"))} {Show(last.Date)}. {state.Text}" };
            return state.Need == Need.Now ? state with { Need = Need.Soon, Text = Say.With($"It has served its time, have it checked. {state.Text}") } : state;
        }
        var now = MileageOn(today);
        if (care.Km is null && care.Months is null) return new(care, Need.Look, Say.It("Changed according to its condition."));
        // A part nobody is known to have changed is as old as the car.
        var over = care.Km is { } km && now?.Km >= km || care.Months is { } m && car.Registered?.AddMonths(m) <= today;
        var usual = Say.With($"Usually lasts about {Usual(care)}.");
        if (!over && (care.Km is not null && now is null || care.Months is not null && car.Registered is null)) return new(care, Need.Look, Say.With($"{usual} It is not known how much the car has done."));
        return over ? new(care, Need.Look, Say.With($"{usual} It is not known when it was changed.")) : new(care, Need.Fine, Say.With($"{usual} The car has not done that much yet."));
    }

    /// <summary>"100,000 km or 6 years".</summary>
    public static string Usual(Care care) => string.Join(Say.It(" or "), new[] { care.Km is { } km ? Km(km) : null, care.Months is { } m ? Long(m) : null }.OfType<string>());
    static string Long(int m) => (m % 12, m / 12) switch { (0, 1) => Say.It("1 year"), (0, < 5) => Say.With($"{m / 12} years^few"), (0, _) => Say.With($"{m / 12} years"), _ => Say.With($"{m} months") };

    CareState Interval(Care care, Entry? last, DateOnly today)
    {
        if (last is null) return care.MissingIsDue ? new(care, Need.Now, Say.It("There is no record of the last time.")) : new(care, Need.Unknown, Say.It("Fill in when it was done last."));
        var (need, parts) = (Need.Fine, new List<string>());
        void Take(double left, double soon, string late, string ahead)
        {
            if (left <= 0) need = Need.Now; else if (left <= soon && need != Need.Now) need = Need.Soon;
            parts.Add(left <= 0 ? late : ahead);
        }
        if (care.Km is { } every && last.Km is { } from && MileageOn(today) is { } now)
        {
            var left = from + every - now.Km;
            // An estimate shown to the last kilometre would look like a reading.
            string Show(double km) => now.Estimated ? Say.With($"about {Km(Math.Round(km / 10) * 10)}") : Km(km);
            Take(left, Math.Min(1000, every / 10.0), Say.With($"overdue by {Show(-left)}"), Say.With($"{Show(left)} left"));
        }
        if (care.Months is { } months)
        {
            var due = DayOf(last.Date).AddMonths(months);
            var days = due.DayNumber - today.DayNumber;
            Take(days, Math.Min(30, months * 3), Say.With($"was due {Maintenance.Show(Same(due))}"), Say.With($"by {Maintenance.Show(Same(due))}"));
            string Same(DateOnly d) => d.ToString(last.Date.Length == 7 ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (parts.Count == 0) return new(care, Need.Unknown, Say.It("Fill in the mileage at which it was done last."));
        var text = string.Join(", ", parts);
        return new(care, need, char.ToUpper(text[0], Say.Culture) + text[1..] + ".");
    }

    CareState TyresOn(Care care, DateOnly today)
    {
        if (Last(Tyres) is not { } last) return new(care, Need.Unknown, Say.It("Write down which ones are on the car now."));
        if (last.Text.StartsWith(AllYear, StringComparison.Ordinal)) return new(care, Need.Fine, Say.It("All-season, not swapped."));
        var mean = Forecast is { } f && today.DayNumber - f.Day.DayNumber <= 3 ? f.Mean : (double?)null;
        // From November to March the law asks for winter tyres on snow and ice; around it the temperature decides.
        var wanted = today.Month is >= 11 or <= 3 ? Winter : today.Month is >= 5 and <= 9 ? Summer : mean is { } m ? m < 7 ? Winter : Summer : null;
        var forecast = mean is { } t ? Say.With($" Next week the average will be {Math.Round(t):0} °C.") : "";
        var has = last.Text.StartsWith(Winter, StringComparison.Ordinal) ? Winter : Summer;
        return wanted is null || wanted == has ? new(care, Need.Fine, Say.With($"You have {Say.It(has)} ones.{forecast}"))
            : new(care, Need.Now, Say.With($"You have {Say.It(has)} ones, it is time for {Say.It(wanted)} ones.{forecast}"));
    }

    public List<CareState> States(DateOnly today) => [.. Cares.Select(c => StateOf(c, today)).OrderBy(s => s.Need)];

    /// <summary>What the owner should hear about today; the same thing again only after a week.</summary>
    public List<CareState> ToTell(DateOnly today)
    {
        var due = States(today).Where(s => s.Need is Need.Now or Need.Soon).ToList();
        foreach (var id in told.Keys.Where(id => due.All(s => Key(s) != id)).ToList()) told.Remove(id);
        var news = due.Where(s => !told.TryGetValue(Key(s), out var day) || today.DayNumber - day.DayNumber >= 7).ToList();
        foreach (var s in news) told[Key(s)] = today;
        return news;

        static string Key(CareState s) => $"{s.Care.Id}:{s.Need}";
    }

    public JsonObject ToJson() => new()
    {
        ["car"] = car.Name,
        ["watched_things"] = new JsonArray([.. Cares.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["name"] = c.Name, ["every_km"] = c.Km, ["every_months"] = c.Months, ["note"] = c.Note.Replace('\n', ' '), ["due_without_entry"] = c.MissingIsDue, ["watched"] = c.Watched,
        })]),
        ["entries"] = new JsonArray([.. Entries.OrderByDescending(e => e.Date, StringComparer.Ordinal).Select(e => (JsonNode)new JsonObject
        {
            ["what"] = e.Care, ["date"] = e.Date, ["km"] = e.Km, ["text"] = e.Text, ["checked_only"] = e.Checked,
        })]),
        ["mileage"] = new JsonObject(mileage.Select(m => KeyValuePair.Create(Iso(m.Key), (JsonNode?)m.Value))),
        ["told"] = new JsonObject(told.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)Iso(t.Value)))),
        ["start_V"] = StartVolts, ["misfires"] = Misfires,
        ["forecast_day"] = Forecast is { } f ? Iso(f.Day) : null, ["forecast_C"] = Forecast?.Mean,
    };

    /// <summary>The text of an entry in the language of the owner. Only the words the application itself put there are translated.</summary>
    public static string Shown(Entry e) => Words(e.Text, w => IsOurs(w) ? Say.It(w) : w);
    static string Present(string text) => Words(text, w => IsOurs(Former.Of(w)) ? Former.Of(w) : w);
    static bool IsOurs(string words) => words is Winter or Summer or AllYear or Estimate;

    /// <summary>The kind of tyres comes first, the remark about the mileage last.</summary>
    static string Words(string text, Func<string, string> put)
    {
        // The remark brings its full stop along.
        var parts = text.Split(". ");
        (parts[0], parts[^1]) = (put(parts[0]), put(parts[^1]));
        return string.Join(". ", parts);
    }

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static Maintenance FromJson(CarProfile car, string json)
    {
        var o = Former.Json(JsonNode.Parse(json))!;
        var book = new Maintenance(car)
        {
            Cares = [.. o["watched_things"]!.AsArray().Select(c => new Care((string)c!["id"]!, (string)c["name"]!, (int?)c["every_km"], (int?)c["every_months"],
                (string)c["note"]!, (bool)c["due_without_entry"]!, (bool)c["watched"]!))],
            Entries = [.. o["entries"]!.AsArray().Select(e => new Entry((string)e!["what"]!, (string)e["date"]!, (double?)e["km"], Present((string)e["text"]!), (bool?)e["checked_only"] ?? false))],
            StartVolts = (double?)o["start_V"], Misfires = (int?)o["misfires"],
        };
        if ((string?)o["forecast_day"] is { } day) book.Forecast = (DayOf(day), (double)o["forecast_C"]!);
        foreach (var (d, km) in o["mileage"]!.AsObject()) book.mileage[DayOf(d)] = (double)km!;
        foreach (var (id, d) in o["told"]!.AsObject()) book.told[id] = DayOf((string)d!);
        // The owner sets only the interval and whether to watch; the rest comes from this version, which may also know about more things.
        for (var i = 0; i < book.Cares.Count; i++)
            if (book.Cares[i] is var c && car.Cares.FirstOrDefault(k => k.Id == c.Id) is { } known) book.Cares[i] = known with { Km = c.Km, Months = c.Months, Watched = c.Watched };
        book.Cares.AddRange(car.Cares.Where(k => book.Cares.All(c => c.Id != k.Id)));
        return book;
    }
}
