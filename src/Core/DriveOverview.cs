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
        var told = DriveAlerts.Told(info, drive.Alerts.All);
        List<Alert> alerts = [.. told, .. drive.Alerts.All.Where(a => told.All(t => t.Id != a.Id))];
        var kilometres = info?["kilometres"] as JsonArray;
        double? Last(string key) => kilometres?.Select(k => (double?)k?[key]).LastOrDefault(v => v is not null);
        var states = DriveSummary.States(info).ToList();
        var codes = states.Select(s => s["codes_stored"]?["codes"] as JsonArray).FirstOrDefault(c => c is not null);
        var catalyst = states.SelectMany(s => s["mode_06"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(t => (string?)t["monitor"] == "21" && (int?)t["maximum"] > 0);
        if (at is { } clock && (double?)info?["clock_behind_s"] is { } behind) at = clock.AddSeconds(behind);
        // A car radio that lost power starts years back; no drive is older than the application.
        if (at?.Year < 2026) at = null;
        return new(name, at, car, drive.Running, Last("driven_km"), drive.Total, drive.Unexplained, drive.TopCoolant,
            (double?)info?["battery"]?["charging_V"], (double?)(info?["battery"]?["starts"] as JsonArray)?.FirstOrDefault()?["lowest_at_start_V"],
            codes is null ? [] : [.. codes.Select(c => (string)c!)], (int?)catalyst?["value"], drive.Sensors.Share, drive.Vacuum.Petrol, drive.Vacuum.Gas, alerts);
    }

    /// <summary>One line under the name of the drive.</summary>
    public string Line()
    {
        var here = Say.Culture;
        var parts = new List<string>();
        if (Running == TimeSpan.Zero) parts.Add(Say.It("engine did not run"));
        else parts.Add($"{Math.Max(1, Math.Round(Running.TotalMinutes)):0} min");
        if (Km is > 0 and var km) parts.Add($"{km.ToString("0.0", here)} km");
        if (Running > TimeSpan.Zero) parts.Add(Misfires == 0 ? Say.It("no misfires") : Say.With($"misfired {Misfires}×{(Unexplained > 0 ? Say.With($", {Unexplained}× of them not on a closing throttle") : Say.It(", always on a closing throttle"))}"));
        if (TopCoolant is { } t) parts.Add(Say.With($"engine at most {t:0} °C"));
        if (Charging is { } c) parts.Add(Say.With($"charging {c.ToString("0.0", here)} V"));
        if (AtStart is { } s) parts.Add(Say.With($"at starting {s.ToString("0.0", here)} V"));
        if (Catalyst is { } k) parts.Add(Say.With($"catalyst test {k}"));
        if (RearShare is { } share) parts.Add(Say.With($"rear sensor swings at {share} % of the front one"));
        if ((VacuumPetrol ?? VacuumGas) is { } v) parts.Add(Say.With($"idle vacuum {v:0} kPa"));
        if (Codes.Count > 0) parts.Add(Say.With($"faults {string.Join(" ", Codes)}"));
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
        if (driven.Count == 0) return [Say.It("No drive with a running engine yet.")];
        var lines = new List<string>();
        foreach (var trouble in driven.SelectMany(d => d.Alerts.Select(a => (Drive: d, Alert: a))).GroupBy(x => x.Alert.Id).OrderByDescending(g => g.Any(x => x.Alert.Urgent)).ThenByDescending(g => g.Count()))
        {
            var (drive, alert) = trouble.Last();
            lines.Add(Say.With($"⚠ {alert.Title}: in {trouble.Count()} of {driven.Count} drives, last on {Day(drive)}. {alert.Text}"));
        }
        if (lines.Count == 0) lines.Add(Say.With($"Nothing strange was found while driving in {driven.Count} drives."));
        var measured = driven.Where(d => d.TopCoolant is not null).ToList();
        if (measured.Count(d => d.TopCoolant < Warmth.Warm) is > 0 and var cold) lines.Add(Say.With($"The engine did not warm up to {Warmth.Warm:0} °C in {cold} of {measured.Count} drives."));
        // What changed can be told only where the order is known.
        var dated = driven.Where(d => d.At is not null).ToList();
        var coded = dated.Where(d => d.Codes.Count > 0).ToList();
        foreach (var (before, after) in coded.Zip(coded.Skip(1)))
            if (after.Codes.Except(before.Codes).ToList() is { Count: > 0 } added) lines.Add(Say.With($"Newly stored faults on {Day(after)}: {string.Join(", ", added)}."));
        if (driven.LastOrDefault(d => d.Codes.Count > 0) is { } last) lines.Add(Say.With($"Last stored faults: {string.Join(", ", last.Codes)}."));
        var tests = dated.Where(d => d.Catalyst is not null).ToList();
        if (tests.Count > 1 && tests.Select(t => t.Catalyst).Distinct().Count() > 1) lines.Add(Say.With($"The result of the catalyst test kept changing (above the limit is bad): {string.Join(", ", tests.Select(t => t.Catalyst))}."));
        var shares = dated.Where(d => d.RearShare is not null).ToList();
        if (shares.Count > 0) lines.Add(Say.With($"In steady driving the rear sensor swings at {string.Join(", ", shares.TakeLast(10).Select(s => s.RearShare))} % of the front one. The calmer it is, the more oxygen the catalyst stores; if the number grew from drive to drive, the catalyst would be getting weaker."));
        foreach (var (fuel, numbers) in new[] { (Say.It("on petrol"), dated.Select(d => d.VacuumPetrol)), (Say.It("on LPG"), dated.Select(d => d.VacuumGas)) })
        {
            List<double> known = [.. numbers.OfType<double>()];
            if (known.Count == 0) continue;
            lines.Add(Say.With($"Intake vacuum at idle {fuel}: {string.Join(", ", known.TakeLast(10).Select(n => n.ToString("0")))} kPa. The higher, the better the engine seals; if it fell from drive to drive, the engine would be sealing worse.")
                + (known.Count < IdleVacuum.Learning ? Say.With($" What is normal will be known after {IdleVacuum.Learning} such drives.") : ""));
            if (IdleVacuum.Weakened(known) is { } weak) lines.Insert(0, Say.With($"⚠ The engine sucks less than before. {IdleVacuum.Advice(weak)}"));
        }
        return lines;
    }

    static string Day(DriveFacts d) => d.At is { } at ? at.ToString(Say.It("d MMM yyyy"), CultureInfo.InvariantCulture) : Say.It("an unknown day");
}
