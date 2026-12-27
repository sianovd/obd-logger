using ObdLogger;
using Xunit;

namespace ObdLogger.Tests;

public class MaintenanceTests
{
    static readonly DateOnly Day = new(2026, 12, 26);
    /// <summary>A made-up history, so that the tests do not depend on what the owner keeps in the folder private.</summary>
    static Maintenance Book() => Maintenance.FromJson(Cars.Dacia, """
        {"watched_things":[],"entries":[{"what":"oil","date":"2026-04","km":150000,"text":""},{"what":"spark_plugs","date":"2025-08","km":142993,"text":""}],
        "mileage":{"2025-08-17":142993,"2026-12-25":158150},"told":{},"start_V":null,"misfires":null,"forecast_day":null,"forecast_C":null}
        """);
    static CareState Of(Maintenance b, string id, DateOnly? day = null) => b.StateOf(b.Cares.First(c => c.Id == id), day ?? Day);

    [Fact]
    public void Oil_is_due_by_distance_or_by_time_whichever_comes_first()
    {
        var book = Book();
        Assert.Equal(Need.Fine, Of(book, "oil").Need);
        Assert.Contains("by Apr 2027", Of(book, "oil").Text);
        Assert.Equal(Need.Now, Of(book, "oil", new(2027, 4, 2)).Need);
        Assert.True(book.SetMileage(Day, 164165));
        Assert.Equal(Need.Soon, Of(book, "oil").Need);
        Assert.True(book.SetMileage(Day.AddDays(1), 165165));
        Assert.Equal(Need.Now, Of(book, "oil", Day.AddDays(1)).Need);
        Assert.False(book.SetMileage(Day.AddDays(2), 100));
    }

    [Fact]
    public void Mileage_is_carried_on_at_the_usual_pace_and_says_so()
    {
        var book = Book();
        Assert.Equal((158150, false), book.MileageOn(new(2026, 12, 25)));
        var (km, estimated) = book.MileageOn(new(2027, 1, 24))!.Value;
        Assert.True(estimated);
        Assert.InRange(km, 159015, 159115); // about 30 km a day
        Assert.Contains("About", Of(book, "oil").Text);
    }

    [Fact]
    public void Unknown_belt_is_due_and_an_unknown_filter_is_only_asked_for()
    {
        var book = Book();
        Assert.Equal(Need.Now, Of(book, "timing_belt").Need);
        Assert.Equal(Need.Unknown, Of(book, "cabin_filter").Need);
    }

    [Theory]
    [InlineData("2026-12-26", null, "summer", Need.Now)]
    [InlineData("2026-12-26", 9.0, "winter", Need.Fine)]
    [InlineData("2026-10-15", 5.0, "summer", Need.Now)]
    [InlineData("2026-10-15", 11.0, "summer", Need.Fine)]
    [InlineData("2027-04-10", 4.0, "winter", Need.Fine)]
    [InlineData("2027-04-10", 10.0, "winter", Need.Now)]
    [InlineData("2027-04-10", null, "winter", Need.Fine)]
    [InlineData("2027-07-01", null, "winter", Need.Now)]
    [InlineData("2027-07-01", 20.0, "all-season", Need.Fine)]
    public void Tyres_follow_the_forecast_and_the_winter_period(string day, double? mean, string on, Need expected)
    {
        var today = DateOnly.Parse(day);
        var book = Book();
        Assert.Equal(Need.Unknown, Of(book, Maintenance.Tyres, today).Need);
        book.Entries.Add(new(Maintenance.Tyres, "2026-10-01", null, on));
        if (mean is { } m) book.Forecast = (today, m);
        Assert.Equal(expected, Of(book, Maintenance.Tyres, today).Need);
        // An old forecast decides nothing.
        if (today.Month is 4 or 10) { book.Forecast = (today.AddDays(-9), 4); Assert.Equal(Need.Fine, Of(book, Maintenance.Tyres, today).Need); }
    }

    [Fact]
    public void The_car_itself_reports_a_weak_battery_and_misfires()
    {
        var book = Book();
        Assert.Equal(Need.Fine, Of(book, Maintenance.Battery).Need);
        (book.StartVolts, book.Misfires) = (8.9, 25);
        Assert.Equal(Need.Now, Of(book, Maintenance.Battery).Need);
        Assert.Equal(Need.Soon, Of(book, Maintenance.Plugs).Need);
    }

    [Fact]
    public void The_same_thing_is_told_again_only_after_a_week_and_the_book_survives_saving()
    {
        var book = Book();
        Assert.Contains(book.ToTell(Day), s => s.Care.Id == "timing_belt");
        book.Forecast = (Day, 1.5);
        book.Entries.Add(new("", "2026-12-26", 158155, "Sensor replaced"));
        book.Cares[0] = book.Cares[0] with { Km = 500, Watched = false };
        var read = Maintenance.FromJson(Cars.Dacia, book.ToJson().ToJsonString());
        Assert.Equal(book.ToJson().ToJsonString(), read.ToJson().ToJsonString());
        Assert.Empty(read.ToTell(Day.AddDays(1)));
        Assert.Contains(read.ToTell(Day.AddDays(7)), s => s.Care.Id == "timing_belt");
        read.Entries.Add(new("timing_belt", "2027-01-02", 158465, ""));
        Assert.DoesNotContain(read.ToTell(new(2027, 1, 20)), s => s.Care.Id == "timing_belt");
    }

    [Fact]
    public void Week_forecast_is_averaged()
    {
        Assert.Equal(5, Weather.WeekMean("""{"daily":{"temperature_2m_mean":[4,6,null]}}"""));
        Assert.Null(Weather.WeekMean("{}"));
        Assert.Contains("latitude=49.8", Weather.WeekUrl(49.8123, 15.4));
    }

    [Fact]
    public void Worn_parts_wait_for_the_garage_until_their_change_is_on_record()
    {
        var book = Book();
        Assert.Equal(Need.Look, Of(book, "shock_absorbers").Need);
        Assert.Contains("100,000 km", Of(book, "shock_absorbers").Text.Replace('\u00a0', ' '));
        Assert.Equal(Need.Look, Of(book, "lpg_tank").Need);
        Assert.Equal(Need.Look, Of(book, "ignition_coil").Need);
        Assert.Equal(Need.Fine, Of(book, "alternator").Need); // 250 000 km, the car has less
        Assert.DoesNotContain(book.ToTell(Day), s => s.Care.Wears);

        book.Entries.Add(new("shock_absorbers", "2026-12-26", 158165, "", true));
        book.Entries.Add(new("ignition_coil", "2026-12-26", 158165, ""));
        Assert.Equal(Need.Fine, Of(book, "shock_absorbers").Need);
        Assert.Contains("Checked", Of(book, "shock_absorbers").Text);
        Assert.Contains("Changed", Of(book, "ignition_coil").Text);
        Assert.Equal(Need.Look, Of(book, "shock_absorbers", new(2028, 1, 5)).Need);

        book.Entries.Add(new("brake_pads", "2026-12-26", 158165, ""));
        Assert.Equal(Need.Fine, Of(book, "brake_pads").Need);
        Assert.True(book.SetMileage(new(2028, 1, 5), 189165));
        Assert.Contains(book.ToTell(new(2028, 1, 5)), s => s.Care.Id == "brake_pads" && s.Need == Need.Soon);
    }

    [Fact]
    public void Valve_clearance_is_due_when_nobody_knows_of_it() => Assert.Equal(Need.Now, Of(Book(), "valve_clearance").Need);

    [Fact]
    public void A_book_from_the_older_version_gets_the_new_things_and_keeps_what_the_owner_set()
    {
        const string old = """
            {"watched_things":[{"id":"lpg_leak_check","name":"LPG inspection","every_km":null,"every_months":18,"note":"old","due_without_entry":false,"watched":false},
            {"id":"own_1","name":"Radio","every_km":null,"every_months":6,"note":"","due_without_entry":false,"watched":true}],
            "entries":[{"what":"oil","date":"2026-04","km":150000,"text":"x"}],"mileage":{"2026-12-25":158150},"told":{},"start_V":null,"misfires":null,"forecast_day":null,"forecast_C":null}
            """;
        var book = Maintenance.FromJson(Cars.Dacia, old);
        var gas = book.Cares.Single(c => c.Id == "lpg_leak_check");
        Assert.Equal((18, false, "Check LPG for leaks"), (gas.Months!.Value, gas.Watched, gas.Name));
        Assert.Equal("Radio", book.Cares.Single(c => c.Id == "own_1").Name);
        Assert.False(book.Entries.Single().Checked);
        Assert.Contains(book.Cares, c => c.Id == "shock_absorbers" && c.Wears);
        Assert.Equal(book.Cares.Count, book.Cares.Select(c => c.Id).Distinct().Count());
    }
}
