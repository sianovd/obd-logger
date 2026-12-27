using System.Globalization;
using System.Text.Json.Nodes;

namespace ObdLogger;

/// <summary>One drive in a few numbers, so that many of them can be put side by side.</summary>
public sealed record DriveFacts(string Name, DateTime? At, string? Car, TimeSpan Running, double? Km, int Misfires, int Unexplained, double? TopCoolant,
    double? Charging, double? AtStart, IReadOnlyList<string> Codes, int? Catalyst, int? RearShare, double? VacuumPetrol, double? VacuumGas, IReadOnlyList<Alert> Alerts)
{
    public static DriveFacts From(string name, DateTime? at, string? car, DriveSummary drive, JsonNode? info)
    {
        // The codes of a drive are told apart from old ones only while driving; the rest of the warnings comes from the values again.
        var told = DriveAlerts.FromJson(info?["upozorneni"]);
        List<Alert> alerts = [.. told, .. drive.Alerts.All.Where(a => told.All(t => t.Id != a.Id))];
        var kilometres = info?["kilometry"] as JsonArray;
        double? Last(string key) => kilometres?.Select(k => (double?)k?[key]).LastOrDefault(v => v is not null);
        // Newer readings come first.
        List<JsonNode?> states = [info?["stav_na_konci"], .. (info?["stavy_za_jizdy"] as JsonArray ?? []).Reverse(), info?["stav_na_zacatku"]];
        var codes = states.Select(s => s?["chyby_ulozene"]?["kody"] as JsonArray).FirstOrDefault(c => c is not null);
        var catalyst = states.SelectMany(s => s?["mode_06"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(t => (string?)t["monitor"] == "21" && (int?)t["maximum"] > 0);
        if (at is { } clock && (double?)info?["hodiny_pozadu_s"] is { } behind) at = clock.AddSeconds(behind);
        // A car radio that lost power starts years back; no drive is older than the application.
        if (at?.Year < 2026) at = null;
        return new(name, at, car, drive.Running, Last("ujeto_km"), drive.Total, drive.Unexplained, drive.TopCoolant,
            (double?)info?["baterie"]?["dobijeni_V"], (double?)(info?["baterie"]?["starty"] as JsonArray)?.FirstOrDefault()?["nejmene_pri_startu_V"],
            codes is null ? [] : [.. codes.Select(c => (string)c!)], (int?)catalyst?["hodnota"], drive.Sensors.Share, drive.Vacuum.Petrol, drive.Vacuum.Gas, alerts);
    }

    /// <summary>One line under the name of the drive.</summary>
    public string Line()
    {
        var czech = CultureInfo.GetCultureInfo("cs-CZ");
        var parts = new List<string>();
        if (Running == TimeSpan.Zero) parts.Add("motor neběžel");
        else parts.Add($"{Math.Max(1, Math.Round(Running.TotalMinutes)):0} min");
        if (Km is > 0 and var km) parts.Add($"{km.ToString("0.0", czech)} km");
        if (Running > TimeSpan.Zero) parts.Add(Misfires == 0 ? "bez vynechání" : $"vynechal {Misfires}×{(Unexplained > 0 ? $", z toho {Unexplained}× bez ubrání plynu" : ", vždy při ubrání plynu")}");
        if (TopCoolant is { } t) parts.Add($"motor nejvíc {t:0} °C");
        if (Charging is { } c) parts.Add($"dobíjení {c.ToString("0.0", czech)} V");
        if (AtStart is { } s) parts.Add($"při startu {s.ToString("0.0", czech)} V");
        if (Catalyst is { } k) parts.Add($"test katalyzátoru {k}");
        if (RearShare is { } share) parts.Add($"zadní sonda kmitá na {share} % přední");
        if ((VacuumPetrol ?? VacuumGas) is { } v) parts.Add($"podtlak na volnoběh {v:0} kPa");
        if (Codes.Count > 0) parts.Add($"chyby {string.Join(" ", Codes)}");
        return string.Join(", ", parts);
    }
}

/// <summary>What repeats and what changed over many drives.</summary>
public static class DriveOverview
{
    /// <param name="drives">Drives of one car.</param>
    public static List<string> Lines(IEnumerable<DriveFacts> drives)
    {
        var driven = drives.Where(d => d.Running > TimeSpan.Zero).OrderBy(d => d.At).ToList();
        if (driven.Count == 0) return ["Zatím žádná jízda s běžícím motorem."];
        var lines = new List<string>();
        foreach (var trouble in driven.SelectMany(d => d.Alerts.Select(a => (Drive: d, Alert: a))).GroupBy(x => x.Alert.Id).OrderByDescending(g => g.Any(x => x.Alert.Urgent)).ThenByDescending(g => g.Count()))
        {
            var (drive, alert) = trouble.Last();
            lines.Add($"⚠ {alert.Title}: v {trouble.Count()} z {driven.Count} jízd, naposledy {Day(drive)}. {alert.Text}");
        }
        if (lines.Count == 0) lines.Add($"V {driven.Count} jízdách jsem za jízdy nenašel nic divného.");
        var measured = driven.Where(d => d.TopCoolant is not null).ToList();
        if (measured.Count(d => d.TopCoolant < Warmth.Warm) is > 0 and var cold) lines.Add($"Motor se nezahřál na {Warmth.Warm:0} °C v {cold} z {measured.Count} jízd.");
        // What changed can be told only where the order is known.
        var dated = driven.Where(d => d.At is not null).ToList();
        var coded = dated.Where(d => d.Codes.Count > 0).ToList();
        foreach (var (before, after) in coded.Zip(coded.Skip(1)))
            if (after.Codes.Except(before.Codes).ToList() is { Count: > 0 } added) lines.Add($"Nově uložené chyby {Day(after)}: {string.Join(", ", added)}.");
        if (driven.LastOrDefault(d => d.Codes.Count > 0) is { } last) lines.Add($"Poslední uložené chyby: {string.Join(", ", last.Codes)}.");
        var tests = dated.Where(d => d.Catalyst is not null).ToList();
        if (tests.Count > 1 && tests.Select(t => t.Catalyst).Distinct().Count() > 1) lines.Add($"Výsledek testu katalyzátoru se měnil (nad limit je špatně): {string.Join(", ", tests.Select(t => t.Catalyst))}.");
        var shares = dated.Where(d => d.RearShare is not null).ToList();
        if (shares.Count > 0) lines.Add($"Zadní sonda při klidné jízdě kmitá na {string.Join(", ", shares.TakeLast(10).Select(s => s.RearShare))} % přední. Čím klidnější, tím víc kyslíku katalyzátor ukládá; kdyby číslo jízdu od jízdy rostlo, slábne.");
        foreach (var (fuel, numbers) in new[] { ("na benzín", dated.Select(d => d.VacuumPetrol)), ("na LPG", dated.Select(d => d.VacuumGas)) })
        {
            List<double> known = [.. numbers.OfType<double>()];
            if (known.Count == 0) continue;
            lines.Add($"Podtlak v sání na volnoběh {fuel}: {string.Join(", ", known.TakeLast(10).Select(n => n.ToString("0")))} kPa. Čím větší, tím líp motor těsní; kdyby jízdu od jízdy klesal, těsní hůř."
                + (known.Count < IdleVacuum.Learning ? $" Co je normální, budu vědět po {IdleVacuum.Learning} takových jízdách." : ""));
            if (IdleVacuum.Weakened(known) is { } weak) lines.Insert(0, $"⚠ Motor hůř saje než dřív. {IdleVacuum.Advice(weak)}");
        }
        return lines;
    }

    static string Day(DriveFacts d) => d.At is { } at ? at.ToString("d. M. yyyy", CultureInfo.InvariantCulture) : "neznámý den";
}
