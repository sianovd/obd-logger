using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>Something on the car that has to be looked after again and again.</summary>
/// <param name="MissingIsDue">An unknown last time counts as never done.</param>
/// <param name="Area">Set for a part that is changed when worn: where on the car it is. Km and Months are then its usual life, if one is known.</param>
public sealed record Care(string Id, string Name, int? Km, int? Months, string Note, bool MissingIsDue = false, bool Watched = true, string Area = "")
{
    public bool Wears => Area != "";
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
    public const string Tyres = "pneumatiky", Plugs = "svicky", Battery = "baterie";
    public const string Winter = "zimní", Summer = "letní", AllYear = "celoroční";
    /// <summary>A healthy battery stays above this while cranking.</summary>
    const double WeakStart = 9.6;
    /// <summary>A few misfires happen on every drive.</summary>
    const int ManyMisfires = 10;
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");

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

    public static string Show(string date) => DayOf(date).ToString(date.Length == 7 ? "M'/'yyyy" : "d. M. yyyy", Czech);
    static string Km(double km) => $"{Math.Round(km).ToString("N0", Czech)} km";

    public CareState StateOf(Care care, DateOnly today)
    {
        if (!care.Watched) return new(care, Need.Off, "Nehlídám.");
        if (care.Id == Tyres) return TyresOn(care, today);
        if (care.Wears) return Wear(care, today);
        var last = Last(care.Id);
        if (care.Id == Battery) return StartVolts < WeakStart
            ? new(care, Need.Now, $"Při posledním startu klesla na {StartVolts.Value.ToString("0.0", Czech)} V. Nech ji změřit.")
            : new(care, Need.Fine, StartVolts is { } v ? $"Při posledním startu nejméně {v.ToString("0.0", Czech)} V." : "Změří se při startu se zapnutým záznamem.");

        var state = Interval(care, last, today);
        if (care.Id == Plugs && Misfires >= ManyMisfires && state.Need != Need.Now)
            return new(care, Need.Soon, $"Při poslední jízdě motor vynechal {Misfires}×. Zkontroluj svíčky, kabely a cívku. {state.Text}");
        return state;
    }

    CareState Wear(Care care, DateOnly today)
    {
        if (Last(care.Id) is { } last)
        {
            var looked = last.Checked || care is { Km: null, Months: null };
            var state = Interval(looked ? care with { Km = LookKm, Months = LookMonths } : care, last, today);
            // Only a part whose change is on record can be announced; the rest waits for a visit to the garage.
            if (looked) return state with { Care = care, Need = state.Need == Need.Fine ? Need.Fine : Need.Look, Text = $"{(last.Checked ? "Zkontrolováno" : "Vyměněno")} {Show(last.Date)}. {state.Text}" };
            return state.Need == Need.Now ? state with { Need = Need.Soon, Text = $"Už má odslouženo, nech ho zkontrolovat. {state.Text}" } : state;
        }
        var now = MileageOn(today);
        if (care.Km is null && care.Months is null) return new(care, Need.Look, "Mění se podle stavu.");
        // A part nobody is known to have changed is as old as the car.
        var over = care.Km is { } km && now?.Km >= km || care.Months is { } m && car.Registered?.AddMonths(m) <= today;
        var usual = $"Obvykle vydrží asi {Usual(care)}.";
        if (!over && (care.Km is not null && now is null || care.Months is not null && car.Registered is null)) return new(care, Need.Look, $"{usual} Nevím, kolik má auto odslouženo.");
        return over ? new(care, Need.Look, $"{usual} Nevím, kdy se měnilo.") : new(care, Need.Fine, $"{usual} Tolik auto ještě nemá.");
    }

    /// <summary>"100 000 km nebo 6 let".</summary>
    public static string Usual(Care care) => string.Join(" nebo ", new[] { care.Km is { } km ? Km(km) : null, care.Months is { } m ? Long(m) : null }.OfType<string>());
    static string Long(int m) => (m % 12, m / 12) switch { (0, 1) => "rok", (0, < 5) => $"{m / 12} roky", (0, _) => $"{m / 12} let", _ => $"{m} měsíců" };

    CareState Interval(Care care, Entry? last, DateOnly today)
    {
        if (last is null) return care.MissingIsDue ? new(care, Need.Now, "Nemám zapsané, kdy to bylo naposled.") : new(care, Need.Unknown, "Doplň, kdy to bylo naposled.");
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
            string Show(double km) => now.Estimated ? $"asi {Km(Math.Round(km / 10) * 10)}" : Km(km);
            Take(left, Math.Min(1000, every / 10.0), $"přejeto o {Show(-left)}", $"zbývá {Show(left)}");
        }
        if (care.Months is { } months)
        {
            var due = DayOf(last.Date).AddMonths(months);
            var days = due.DayNumber - today.DayNumber;
            Take(days, Math.Min(30, months * 3), $"termín byl {Maintenance.Show(Same(due))}", $"do {Maintenance.Show(Same(due))}");
            string Same(DateOnly d) => d.ToString(last.Date.Length == 7 ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (parts.Count == 0) return new(care, Need.Unknown, "Doplň, při kolika kilometrech to bylo naposled.");
        var text = string.Join(", ", parts);
        return new(care, need, char.ToUpper(text[0], Czech) + text[1..] + ".");
    }

    CareState TyresOn(Care care, DateOnly today)
    {
        if (Last(Tyres) is not { } last) return new(care, Need.Unknown, "Zapiš, které máš teď na autě.");
        if (last.Text.StartsWith(AllYear, StringComparison.Ordinal)) return new(care, Need.Fine, "Celoroční, nepřezouvá se.");
        var mean = Forecast is { } f && today.DayNumber - f.Day.DayNumber <= 3 ? f.Mean : (double?)null;
        // From November to March the law asks for winter tyres on snow and ice; around it the temperature decides.
        var wanted = today.Month is >= 11 or <= 3 ? Winter : today.Month is >= 5 and <= 9 ? Summer : mean is { } m ? m < 7 ? Winter : Summer : null;
        var forecast = mean is { } t ? $" Příští týden bude v průměru {Math.Round(t):0} °C." : "";
        var has = last.Text.StartsWith(Winter, StringComparison.Ordinal) ? Winter : Summer;
        return wanted is null || wanted == has ? new(care, Need.Fine, $"Máš {has}.{forecast}")
            : new(care, Need.Now, $"Máš {has}, je čas na {wanted}.{forecast}");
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
        ["auto"] = car.Name,
        ["co_hlidat"] = new JsonArray([.. Cares.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["nazev"] = c.Name, ["po_km"] = c.Km, ["po_mesicich"] = c.Months, ["poznamka"] = c.Note, ["bez_zapisu_hned"] = c.MissingIsDue, ["hlidat"] = c.Watched,
        })]),
        ["zapisy"] = new JsonArray([.. Entries.OrderByDescending(e => e.Date, StringComparer.Ordinal).Select(e => (JsonNode)new JsonObject
        {
            ["co"] = e.Care, ["datum"] = e.Date, ["km"] = e.Km, ["text"] = e.Text, ["jen_kontrola"] = e.Checked,
        })]),
        ["stav_km"] = new JsonObject(mileage.Select(m => KeyValuePair.Create(Iso(m.Key), (JsonNode?)m.Value))),
        ["upozorneno"] = new JsonObject(told.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)Iso(t.Value)))),
        ["start_V"] = StartVolts, ["vynechani"] = Misfires,
        ["predpoved_den"] = Forecast is { } f ? Iso(f.Day) : null, ["predpoved_C"] = Forecast?.Mean,
    };

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static Maintenance FromJson(CarProfile car, string json)
    {
        var o = JsonNode.Parse(json)!;
        var book = new Maintenance(car)
        {
            Cares = [.. o["co_hlidat"]!.AsArray().Select(c => new Care((string)c!["id"]!, (string)c["nazev"]!, (int?)c["po_km"], (int?)c["po_mesicich"],
                (string)c["poznamka"]!, (bool)c["bez_zapisu_hned"]!, (bool)c["hlidat"]!))],
            Entries = [.. o["zapisy"]!.AsArray().Select(e => new Entry((string)e!["co"]!, (string)e["datum"]!, (double?)e["km"], (string)e["text"]!, (bool?)e["jen_kontrola"] ?? false))],
            StartVolts = (double?)o["start_V"], Misfires = (int?)o["vynechani"],
        };
        if ((string?)o["predpoved_den"] is { } day) book.Forecast = (DayOf(day), (double)o["predpoved_C"]!);
        foreach (var (d, km) in o["stav_km"]!.AsObject()) book.mileage[DayOf(d)] = (double)km!;
        foreach (var (id, d) in o["upozorneno"]!.AsObject()) book.told[id] = DayOf((string)d!);
        // The owner sets only the interval and whether to watch; the rest comes from this version, which may also know about more things.
        for (var i = 0; i < book.Cares.Count; i++)
            if (book.Cares[i] is var c && car.Cares.FirstOrDefault(k => k.Id == c.Id) is { } known) book.Cares[i] = known with { Km = c.Km, Months = c.Months, Watched = c.Watched };
        book.Cares.AddRange(car.Cares.Where(k => book.Cares.All(c => c.Id != k.Id)));
        return book;
    }
}
