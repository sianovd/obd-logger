using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ObdLogger;

public interface IRecordingStore
{
    Stream CreateCsv(string name);
    /// <summary>Replaces the whole side file.</summary>
    void WriteInfo(string name, string json);
    /// <summary>A device that lost its clock can come to the same time twice.</summary>
    bool Exists(string name) => false;
}

/// <summary>Connecting: no adapter yet. Preparing: the adapter answers. WaitingForCar: the car does not,
/// usually with the ignition off. Checking: the car answers and its values are being found.</summary>
public enum RecordingState { Connecting, Preparing, WaitingForCar, Checking, Recording, Finishing, Finished }

public sealed record Progress(
    string Name, RecordingState State, TimeSpan Elapsed, int Reconnects,
    IReadOnlyDictionary<string, double> Latest, IReadOnlyDictionary<string, double> PerSecond,
    int Misfires = 0, int Marks = 0, double? RestingVolts = null, IReadOnlyList<string>? Summary = null, CarProfile? Car = null, IReadOnlyList<Alert>? Alerts = null, string? Warmth = null);

/// <summary>One recording from Start to Stop, or until the engine has not run for the idle limit (10 minutes).
/// A lost connection leaves a marked gap in the same file.</summary>
public sealed class Recording(
    Func<CancellationToken, Task<ILink>> connect, IRecordingStore store, Func<string> adapterName, Func<CancellationToken, Task<JsonObject>> weather,
    Garage garage, TimeSpan? idleLimit = null, Func<Place?>? place = null)
{
    /// <summary>The file is opened before the car answers, so its name cannot say which car it is.</summary>
    public const string NamePrefix = "drive-";
    static readonly TimeSpan FinishLimit = TimeSpan.FromSeconds(20);
    static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(5);
    const int FailuresBeforeReconnect = 5;
    const int FastInARow = 3;
    static readonly TimeSpan EngineStopped = TimeSpan.FromSeconds(3);
    readonly TimeSpan idleLimit = idleLimit ?? TimeSpan.FromMinutes(10);

    // Engine load is missing here for the same reason as in Signals.
    static readonly string[] FreezeFrame = ["02", "03", "05", "06", "07", "0B", "0C", "0D", "0E", "0F"];

    /// <summary>One request to the control unit and the values it brings.</summary>
    sealed class Job(string command, IReadOnlyList<Signal> signals, Speed speed)
    {
        public string Command { get; set; } = command;
        /// <summary>The usual way of asking, for a value that has not yet answered the quick one.</summary>
        public string? Usual { get; set; }
        public int Misses { get; set; }
        public IReadOnlyList<Signal> Signals => signals;
        public Speed Speed => speed;
        public TimeSpan Next;
        public TimeSpan Period => speed switch
        {
            Speed.Fast => TimeSpan.FromMilliseconds(50),
            Speed.Medium => TimeSpan.FromSeconds(1),
            _ => TimeSpan.FromSeconds(5),
        };
    }

    readonly JsonObject info = new();
    readonly JsonArray events = new();
    readonly Dictionary<string, double> latest = new();
    readonly Dictionary<string, double> first = new();
    readonly HashSet<string> fuels = [];
    readonly Dictionary<string, Queue<TimeSpan>> arrivals = new();
    readonly BatteryWatch battery = new();
    readonly DriveSummary summary = new();
    public DriveSummary Summary => summary;
    public double? Mileage => route.Mileage;
    /// <summary>The car that answered; until then nobody can tell.</summary>
    public CarProfile? Car { get; private set; }
    /// <summary>What it will be recognized by next time.</summary>
    public string Print { get; private set; } = "";
    readonly RouteLog route = new(place ?? (() => null));
    readonly System.Collections.Concurrent.ConcurrentQueue<TimeSpan> pressed = new();
    readonly System.Collections.Concurrent.ConcurrentQueue<(TimeSpan At, string Name, double Value, string Unit, string Raw)> outside = new();
    readonly JsonArray phases = new();
    Choice choice = Choice.Nothing;
    string? protocol;
    List<Job>? jobs;
    List<Job> extras = [], rare = [];
    int nextExtra;
    JsonArray missing = new();
    static readonly TimeSpan CodesPeriod = TimeSpan.FromSeconds(30), TestsPeriod = TimeSpan.FromMinutes(5);
    /// <summary>Reply to the last request of a round.</summary>
    ElmReply answer = null!;
    TimeSpan testsDue;
    string lastCodes = "";
    readonly Dictionary<string, string> lastRead = [];
    readonly JsonArray during = new();
    Task<JsonObject>? weatherTask;
    TimeSpan extraDue, requestTime = TimeSpan.FromMilliseconds(120);
    CsvLog? csv;
    string name = "";
    int request, reconnects;
    bool startSnapshotDone, endSnapshotDone, disconnected;
    TimeSpan? engineRan;
    DateTime engineRanAt = DateTime.UtcNow;
    CancellationTokenSource idle = null!;
    RecordingState state = RecordingState.Connecting;

    public event Action<Progress>? Changed;

    /// <summary>Values as they come, for the charts.</summary>
    public History History { get; } = new();

    /// <summary>The owner began to write a note at that moment. Callable from any thread.</summary>
    public void Mark(DateTimeOffset when)
    {
        if (csv is not { } open) return;
        var at = open.Elapsed - (DateTimeOffset.Now - when);
        pressed.Enqueue(at > TimeSpan.Zero ? at : TimeSpan.Zero);
    }

    /// <summary>A value that does not come from the car, such as what the phone feels. Callable from any thread.</summary>
    public void Outside(string signal, double value, string unit, string raw = "")
    {
        if (csv is { } open && state is not (RecordingState.Finishing or RecordingState.Finished)) outside.Enqueue((open.Elapsed, signal, value, unit, raw));
    }

    void WriteOutside()
    {
        while (outside.TryDequeue(out var o))
        {
            csv!.Write(o.At, ++request, "", o.Name, o.Value, o.Unit, "ok", o.Raw);
            Arrived(o.Name, o.Value, o.At);
        }
    }

    public async Task RunAsync(CancellationToken stopPressed)
    {
        // A forgotten Stop must not keep the phone reconnecting for hours.
        using var ending = idle = CancellationTokenSource.CreateLinkedTokenSource(stopPressed);
        idle.CancelAfter(idleLimit);
        var stop = idle.Token;
        var started = DateTime.Now;
        engineRanAt = DateTime.UtcNow;
        while (store.Exists(name = $"{NamePrefix}{started:yyyy-MM-dd_HH-mm-ss}")) started = started.AddSeconds(1);
        using (csv = new CsvLog(store.CreateCsv(name), name))
        {
            info["session_id"] = name;
            info["language"] = Say.Language;
            info["started"] = started.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
            info["events"] = events;
            info["connecting"] = phases;
            info["ended"] = "interrupted, the device was switched off";
            info["states_during_drive"] = during;
            SaveInfo();

            using var weatherStop = new CancellationTokenSource();
            weatherTask = FindWeatherAsync(weatherStop.Token);
            ILink? link = null;
            ElmChannel? elm = null;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        Report(RecordingState.Connecting);
                        link = await connect(stop);
                        elm = new ElmChannel(link);
                        Report(RecordingState.Preparing);
                        await PrepareAsync(elm, stop);
                        await ReadLoopAsync(elm, stop);
                    }
                    catch (Exception e) when (e is LinkLostException or IOException or TimeoutException)
                    {
                        Note($"connection lost: {e.Message}");
                        // One row marks the whole gap, however many tries it takes.
                        if (!disconnected) csv!.Write(csv!.Elapsed, ++request, "", "connection", null, "", "disconnected", "");
                        disconnected = true;
                        csv!.Flush();
                        reconnects++;
                        // A car radio falls asleep with the ignition, and what it wakes into is another drive.
                        if (DateTime.UtcNow - engineRanAt > idleLimit) break;
                        // It may also be switched off now, so what is known is saved at once.
                        Conclude();
                        SaveInfo();
                        link?.Dispose();
                        link = null;
                        elm = null;
                        await Task.Delay(TimeSpan.FromSeconds(1), stop);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                Report(RecordingState.Finishing);
                info["ended"] = stopPressed.IsCancellationRequested ? "Stop" : "by itself, the engine had not run for a while";
                if (elm is not null && startSnapshotDone && !endSnapshotDone)
                {
                    using var limit = new CancellationTokenSource(FinishLimit);
                    try { info["state_at_end"] = await SnapshotAsync(elm, limit.Token); }
                    catch (Exception e) when (e is LinkLostException or OperationCanceledException)
                    { Note($"final reading incomplete: {e.Message}"); }
                }
                link?.Dispose();
                Conclude();
                SaveInfo();
                csv!.Flush();
                // Everything from the car is saved by now; the weather gets a moment more.
                weatherStop.CancelAfter(TimeSpan.FromSeconds(3));
                await Task.WhenAny(weatherTask, Task.Delay(TimeSpan.FromSeconds(5)));
                TakeWeather();
                info["weather"] ??= new JsonObject { ["state"] = "not found in time" };
                SaveInfo();
                Report(RecordingState.Finished);
            }
        }
    }

    /// <summary>Everything that sums the drive up so far; done again and again, because a car radio can lose its power at any moment.</summary>
    void Conclude()
    {
        info["adapter"] = adapterName();
        // Read from the car, so nobody has to fill anything in before starting.
        info["fuel"] = fuels.Count == 0 ? Car?.Fuels.Count == 1 ? Car.Fuels[0] : "unknown" : string.Join(" and ", fuels.Order(StringComparer.Ordinal));
        info["coolant_at_start_C"] = first.TryGetValue("coolant", out var coolant) ? coolant : null;
        info["air_at_start_C"] = first.TryGetValue("intake_air", out var air) ? air : null;
        info["battery"] = battery.Summary();
        WriteMarks();
        if (state == RecordingState.Finishing) route.Finish(csv!.Elapsed);
        info["kilometres"] = route.ToJson();
        if (route.Range() is { } km) summary.Mileage(km.From, km.To);
        summary.Battery(battery.LowestAtStart, battery.Charging, battery.Resting);
        if (Codes("state_at_start") is { } before) summary.Codes(before, Codes("state_at_end") ?? (lastCodes == "" ? before : lastCodes.Split('|')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        info["summary"] = summary.ToJson();
        info["duration_s"] = Math.Round(csv!.Elapsed.TotalSeconds, 1);
        info["reconnects"] = reconnects;
        info["warnings"] = summary.Alerts.ToJson();
        TakeWeather();
    }

    void TakeWeather()
    {
        if (weatherTask is { IsCompletedSuccessfully: true, Result: var found } && found.Parent is null) info["weather"] = found;
    }

    /// <summary>Never fails: a missing weather report must not touch the recording.</summary>
    async Task<JsonObject> FindWeatherAsync(CancellationToken ct)
    {
        try { return await weather(ct); }
        catch (Exception e) { return new JsonObject { ["state"] = $"unknown: {e.Message}" }; }
    }

    async Task PrepareAsync(ElmChannel elm, CancellationToken stop)
    {
        IReadOnlyList<string> expected = protocol is null ? garage.Expected.Protocols : [protocol];
        info["adapter_version"] = await Adapter.SetUpAsync(elm, expected[0], stop);
        Report(RecordingState.WaitingForCar);
        (protocol, var first) = await Adapter.WaitForCarAsync(elm, expected, Car is null ? garage.OtherProtocols : [], async () =>
        {
            // A silent unit before the first start means the ignition is off.
            if (startSnapshotDone || (await Adapter.VoltageAsync(elm, stop)).Volts is not { } volts) return;
            battery.Rest(volts);
            latest["adapter_voltage"] = volts;
            Report(RecordingState.WaitingForCar);
        }, stop);
        if (Car is null) Meet(first);
        Report(RecordingState.Checking);
        // Each drive starts elsewhere in the long list, or short ones would never reach its end.
        if (jobs is null) nextExtra = Random.Shared.Next(1000);
        jobs ??= await FindJobsAsync(elm, first, stop);
        if (!startSnapshotDone)
        {
            if (Car!.IdentRequest is { } ident) info[$"ident_{ident}"] = Adapter.Describe(await Adapter.AskAsync(elm, ident, stop));
        }
        SaveInfo();
        Report(RecordingState.Recording);
    }

    void Meet(ElmReply first)
    {
        Print = Garage.PrintOf(protocol!, first);
        Car = garage.Recognize(protocol!, Print);
        choice = garage.ChoiceFor(Car);
        summary.Alerts.Known(garage.KnownTroubles(Car));
        summary.VacuumBefore = garage.Vacuum(Car);
        info["car"] = Car.Name;
        info["profile"] = new JsonArray([.. Car.Layers.Select(l => (JsonNode)l)]);
        info["protocol"] = protocol;
        info["print"] = Print;
        foreach (var (key, text) in Car.Remarks) info[key] = text;
    }

    async Task<List<Job>> FindJobsAsync(ElmChannel elm, ElmReply first, CancellationToken stop)
    {
        var bitmaps = new List<string>();
        var supported = await Adapter.SupportedAsync(elm, first, 0x40, bitmaps, stop);
        info["value_maps"] = new JsonArray([.. bitmaps.Select(b => (JsonNode)b)]);
        var main = Car!.Standard.Where(s => !choice.Skipped.Contains("01" + s.Id)).ToList();

        missing = new();
        var found = new List<Job>();
        foreach (var signal in main.Where(s => !supported.Contains(s.Id)))
            missing.Add($"{signal.Id} {signal.Name}");
        foreach (var group in main.Where(s => supported.Contains(s.Id)).GroupBy(s => s.Speed))
        {
            // The K-Line takes one value at a time.
            var joined = elm.Bus == Bus.Can ? Signals.JoinableOrder([.. group]) : null;
            if (joined is not null)
            {
                var command = Signals.StandardCommand(joined);
                var test = await Adapter.AskAsync(elm, command, stop);
                if (test.Status == ReplyStatus.Ok && Signals.DecodeStandard(test.Payload, joined)?.Count == joined.Count)
                {
                    found.Add(new Job(command, joined, group.Key));
                    continue;
                }
                Note($"joined request {command} failed, values are read one by one");
            }
            found.AddRange(group.Select(s => new Job(Signals.StandardCommand([s]), [s], s.Speed)));
        }

        var others = Car.Makers.Where(s => !choice.Skipped.Contains(s.Id)).Concat(choice.Extra.Select(v =>
            // Among the many extra values its turn would come only once in several kilometres.
            v.Id == RouteLog.Odometer ? v.ToSignal() with { Speed = Speed.Slow } : v.ToSignal())).Concat(choice.Rare.Select(v => v.ToSignal() with { Speed = Speed.Rare }));
        foreach (var signal in others)
        {
            if (!signal.IsMakers)
            {
                if (supported.Contains(signal.Id)) found.Add(new Job(Signals.StandardCommand([signal]), [signal], signal.Speed));
                else missing.Add($"{signal.Id} {signal.Name}");
                continue;
            }
            // There are up to hundreds of them, so whether they can be read shows only on their turn; the engine may be starting now.
            if (signal.Speed >= Speed.Extra) { found.Add(new Job(signal.Id, [signal], signal.Speed)); continue; }
            var answer = await Adapter.AskAsync(elm, signal.Id, stop);
            if (answer.Status is ReplyStatus.NoData or ReplyStatus.Timeout) answer = await Adapter.AskAsync(elm, signal.Id, stop);
            if (answer.Status == ReplyStatus.Ok && Signals.DecodeMakers(answer.Payload, signal) is { } value)
            {
                if (signal.Id == RouteLog.Odometer) route.Total(csv!.Elapsed, value);
                found.Add(new Job(signal.Id, [signal], signal.Speed));
            }
            else missing.Add($"{signal.Id} {signal.Name}: {Adapter.Describe(answer)}");
        }
        if (found.Count == 0) throw new LinkLostException("The control unit offered no readable value.");
        info["values_read"] = new JsonArray([.. found.SelectMany(j => j.Signals).Select(s => (JsonNode)$"{s.Id} {s.Name}")]);
        info["values_unsupported"] = missing;
        await SpeedUpAsync(elm, found, stop);
        extras = [.. found.Where(j => j.Speed == Speed.Extra)];
        rare = [.. found.Where(j => j.Speed == Speed.Rare)];
        found.RemoveAll(j => j.Speed >= Speed.Extra);
        return found;
    }

    /// <summary>Told how many frames to expect, the adapter answers at once instead of waiting for
    /// more. Not every adapter knows it, so it is measured and used only where it is faster.</summary>
    async Task SpeedUpAsync(ElmChannel elm, List<Job> found, CancellationToken stop)
    {
        var tested = found.FirstOrDefault(j => j.Speed == Speed.Fast);
        if (tested is null || Shorter(tested) is not { } command) return;
        var plain = await TimeAsync(tested.Command, tested);
        var counted = await TimeAsync(command, tested);
        info["request_time_ms"] = new JsonObject { ["plain"] = plain?.TotalMilliseconds, ["with_reply_count"] = counted?.TotalMilliseconds };
        if (plain is { } usual) requestTime = usual;
        if (counted is not { } quick || plain is { } p && quick >= p) return;
        requestTime = quick;
        foreach (var job in found)
        {
            if (Shorter(job) is not { } shorter) continue;
            if (job.Speed >= Speed.Extra) { (job.Usual, job.Command) = (job.Command, shorter); continue; }
            var reply = await Adapter.AskAsync(elm, shorter, stop);
            if (Values(job, reply) is { Count: > 0 } values && values.Count == job.Signals.Count) job.Command = shorter;
        }

        async Task<TimeSpan?> TimeAsync(string asked, Job job)
        {
            var times = new List<TimeSpan>();
            for (var i = 0; i < 7; i++)
            {
                var from = csv!.Elapsed;
                var reply = await Adapter.AskAsync(elm, asked, stop);
                if (reply.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted (voltage dip).");
                if (Values(job, reply)?.Count == job.Signals.Count) times.Add(csv!.Elapsed - from);
                else if (i - times.Count >= 1) return null; // one bad reply can be chance, two are not
            }
            return times.Order().ElementAt(times.Count / 2);
        }

        static string? Shorter(Job job)
        {
            if (job.Signals[0].IsMakers)
                return job.Signals[0].Length is > 0 and <= 4 && CommandGuard.IsAllowed(job.Command + "1") ? job.Command + "1" : null;
            var count = Signals.Frames(job.Signals).ToString();
            return Signals.JoinableOrder(job.Signals, count) is { } order ? Signals.StandardCommand(order) + count : null;
        }
    }

    async Task ReadLoopAsync(ElmChannel elm, CancellationToken stop)
    {
        var failures = 0;
        var fastInARow = 0;
        var nextVoltage = csv!.Elapsed;
        foreach (var job in jobs!) job.Next = csv!.Elapsed;
        extraDue = csv!.Elapsed;
        IEnumerator<string>? round = null;
        JsonObject read = new();
        var full = false;
        TimeSpan roundDue = csv!.Elapsed, stepDue = default;

        while (!stop.IsCancellationRequested)
        {
            var now = csv!.Elapsed;
            if (now >= nextVoltage)
            {
                // Often while the engine stands: the dip under the starter lasts about a second.
                nextVoltage = now + (latest.GetValueOrDefault("engine_speed") > BatteryWatch.RunningSpeed ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(300));
                await ReadAdapterVoltageAsync(elm, stop);
            }

            WriteMarks();
            WriteOutside();
            if (round is null && now >= roundDue)
            {
                full = !startSnapshotDone || now >= testsDue;
                round = Round(read = new(), full, elm.Bus).GetEnumerator();
            }
            if (round is not null && now >= stepDue)
            {
                // The first one is wanted soon, the later ones are spread out so that they hardly slow the rest down.
                stepDue = now + (startSnapshotDone ? TimeSpan.FromSeconds(1) : requestTime * 4);
                if (round.MoveNext())
                {
                    answer = await Adapter.AskAsync(elm, round.Current, stop);
                    if (answer.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted (voltage dip).");
                }
                else
                {
                    round = null;
                    RoundDone(read, full);
                    roundDue = testsDue == TimeSpan.Zero ? TimeSpan.Zero : csv!.Elapsed + CodesPeriod;
                }
            }

            if (extras.Count + rare.Count > 0 && now >= extraDue)
            {
                // The owner's extra values take a tenth of the time, so the main ones stay dense.
                extraDue = now + requestTime * 10;
                var list = rare.Count > 0 && (extras.Count == 0 || nextExtra % 2 == 1) ? rare : extras;
                var extra = list[(list == rare || rare.Count > 0 ? nextExtra / (extras.Count > 0 && rare.Count > 0 ? 2 : 1) : nextExtra) % list.Count];
                nextExtra++;
                var told = await Adapter.AskAsync(elm, extra.Command, stop);
                if (Record(extra, told)) (extra.Misses, extra.Usual) = (0, null);
                else if (extra.Usual is { } usual) (extra.Command, extra.Usual) = (usual, null);
                // While the unit is silent as a whole, the value is not to blame.
                else if (failures == 0 && told.Status != ReplyStatus.AdapterReset && (told.Status == ReplyStatus.Refused || ++extra.Misses >= 2))
                {
                    list.Remove(extra);
                    missing.Add($"{extra.Signals[0].Id} {extra.Signals[0].Name}: {Adapter.Describe(told)}");
                }
                if (told.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted (voltage dip).");
            }

            // When the adapter cannot keep up, the slower values give way first, but they still
            // get every fourth request.
            var due = jobs.Where(j => j.Next <= now).ToList();
            var fast = due.Where(j => j.Speed == Speed.Fast).MinBy(j => j.Next);
            var other = due.Where(j => j.Speed != Speed.Fast).MinBy(j => j.Next);
            var next = fast is not null && (other is null || fastInARow < FastInARow) ? fast : other;
            if (next is null)
            {
                var wait = jobs.Min(j => j.Next) - now;
                await Task.Delay(wait > TimeSpan.FromMilliseconds(1) ? wait : TimeSpan.FromMilliseconds(1), stop);
                continue;
            }
            fastInARow = next.Speed == Speed.Fast ? fastInARow + 1 : 0;
            next.Next = now + next.Period;

            var reply = await Adapter.AskAsync(elm, next.Command, stop);
            failures = Record(next, reply) ? 0 : failures + 1;
            if (failures == 0) disconnected = false;
            // The control unit goes silent with the ignition, so the final reading is taken as soon as the engine stops.
            if (engineRan is { } ran && !endSnapshotDone && csv!.Elapsed - ran > EngineStopped && latest["engine_speed"] == 0)
            {
                info["state_at_end"] = await SnapshotAsync(elm, stop);
                endSnapshotDone = true;
                Conclude();
                SaveInfo();
            }
            if (reply.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted (voltage dip).");
            if (failures >= FailuresBeforeReconnect) throw new LinkLostException("The control unit stopped answering.");
            Report(RecordingState.Recording);
        }
    }

    static Dictionary<string, double>? Values(Job job, ElmReply reply)
    {
        if (reply.Status != ReplyStatus.Ok) return null;
        if (!job.Signals[0].IsMakers) return Signals.DecodeStandard(reply.Payload, job.Signals);
        return Signals.DecodeMakers(reply.Payload, job.Signals[0]) is { } single ? new() { [job.Signals[0].Id] = single } : null;
    }

    void WriteMarks()
    {
        while (pressed.TryDequeue(out var at))
        {
            csv!.Write(at, ++request, "", "note", 1, "", "ok", "");
            History.Add("note", at.TotalSeconds, 1);
            summary.Mark(at);
        }
    }

    string[]? Codes(string snapshot) =>
        info[snapshot]?["codes_stored"]?["codes"] is JsonArray codes ? [.. codes.Select(c => (string)c!)] : null;

    bool Record(Job job, ElmReply reply)
    {
        var at = csv!.Elapsed;
        request++;
        var values = Values(job, reply);
        var failure = reply.Status switch
        {
            ReplyStatus.Ok => "parse_error",
            ReplyStatus.NoData or ReplyStatus.Refused => "no_data",
            ReplyStatus.Timeout => "timeout",
            ReplyStatus.AdapterReset => "disconnected",
            _ => "parse_error",
        };
        // The reply is kept even when nobody knows its meaning yet.
        var untranslated = job.Speed == Speed.Rare && reply.Status == ReplyStatus.Ok && !(values?.Values.Any(v => !double.IsNaN(v)) ?? false);
        foreach (var signal in job.Signals)
        {
            double? value = values is not null && values.TryGetValue(signal.Id, out var v) && !double.IsNaN(v) ? v : null;
            csv!.Write(at, request, signal.Id, signal.Name, value, signal.Unit, value is not null ? "ok" : untranslated ? "raw" : failure, reply.Raw);
            if (value is null) continue;
            Arrived(signal.Name, value.Value, at);
            if (signal.Id == "0D" && route.Speed(at, value.Value) || signal.Id == RouteLog.Odometer && route.Total(at, value.Value)) SaveRoute();
        }
        return untranslated || values is { Count: > 0 };
    }

    async Task ReadAdapterVoltageAsync(ElmChannel elm, CancellationToken stop)
    {
        var (value, text) = await Adapter.VoltageAsync(elm, stop);
        csv!.Write(csv!.Elapsed, ++request, "ATRV", "adapter_voltage", value, "V", value is null ? "parse_error" : "ok", text);
        if (value is not null) Arrived("adapter_voltage", value.Value, csv!.Elapsed);
        if (value is not null) battery.Voltage(csv!.Elapsed, value.Value);
        if (battery.LowestAtStart is { } lowest) latest["voltage_at_start"] = lowest;
    }

    async Task<JsonObject> SnapshotAsync(ElmChannel elm, CancellationToken stop)
    {
        var result = new JsonObject();
        foreach (var command in Round(result, true, elm.Bus)) answer = await Adapter.AskAsync(elm, command, stop);
        Troubles(result);
        return result;
    }

    string? lastCatalyst;

    void RoundDone(JsonObject read, bool full)
    {
        if (full) testsDue = csv!.Elapsed + TestsPeriod;
        Troubles(read);
        var codes = string.Join('|', new[] { "codes_stored", "codes_pending", "codes_permanent" }.Select(k => string.Join(' ', (read[k]?["codes"] as JsonArray ?? []).Select(c => (string)c!))));
        // A new code brings its freeze frame, so that one is read right away.
        if (!full && codes != lastCodes) testsDue = TimeSpan.Zero;
        lastCodes = codes;
        // The result of the catalyst test is read right after the test, while it is known what the engine was doing.
        var catalyst = (string?)read["tests_in_drive"]?["catalyst"];
        if (!full && catalyst == Signals.Done && lastCatalyst == Signals.Waits) testsDue = TimeSpan.Zero;
        lastCatalyst = catalyst ?? lastCatalyst;
        if (!startSnapshotDone)
        {
            info["state_at_start"] = read;
            startSnapshotDone = true;
            Changes(read);
        }
        else if (Changes(read) is { } news) during.Add(news);
        Conclude();
        SaveInfo();
    }

    /// <summary>Only what differs from the reading before; null when nothing does.</summary>
    JsonObject? Changes(JsonObject read)
    {
        var news = new JsonObject();
        foreach (var (key, value) in read)
        {
            if (key is "at_s" or "total_km" || value is null) continue;
            if (key == "mode_06")
            {
                var tests = value.AsArray().OfType<JsonObject>().Where(t => Differs($"{t["monitor"]}/{t["test"]}", t)).Select(t => t.DeepClone()).ToArray();
                if (tests.Length > 0) news[key] = new JsonArray(tests);
            }
            else if (Differs(key, value)) news[key] = value.DeepClone();
        }
        if (news.Count == 0) return null;
        (news["at_s"], news["total_km"]) = (read["at_s"]!.DeepClone(), read["total_km"]?.DeepClone());
        return news;

        bool Differs(string key, JsonNode value)
        {
            var text = value.ToJsonString();
            if (lastRead.TryGetValue(key, out var before) && before == text) return false;
            lastRead[key] = text;
            return true;
        }
    }

    void Troubles(JsonObject read)
    {
        IEnumerable<string> Of(string key) => (read[key]?["codes"] as JsonArray ?? []).Select(c => (string)c!);
        // An unanswered question says nothing about the codes.
        if (((string?)read["codes_stored"]?["reply"])?.StartsWith("43") != true) return;
        summary.Alerts.Codes(csv!.Elapsed, Of("codes_stored"), Of("codes_pending"));
        if (read["mode_06"] is JsonArray tests) summary.Alerts.SelfTests(csv!.Elapsed, tests);
        if (read["freeze_frame"] is not null) summary.Alerts.Learned();
    }

    /// <summary>Fault codes and, in a full round, the freeze frame and the stored self-tests; all of it is only read.
    /// Gives the requests one by one and takes each reply from the field, so that the drive can be read in between.</summary>
    IEnumerable<string> Round(JsonObject result, bool full, Bus bus)
    {
        (result["at_s"], result["total_km"]) = (Math.Round(csv!.Elapsed.TotalSeconds, 1), route.Mileage);
        foreach (var (command, label) in new[] { ("03", "codes_stored"), ("07", "codes_pending"), ("0A", "codes_permanent") })
        {
            // Lasting codes and today's form of the self-tests are younger than the K-Line.
            if (command == "0A" && bus == Bus.KLine) continue;
            yield return command;
            var reply = answer;
            var codes = new JsonArray();
            if (reply.Status == ReplyStatus.Ok)
                for (var i = 2; i + 1 < reply.Payload.Length; i += 2)
                    if (reply.Payload[i] != 0 || reply.Payload[i + 1] != 0)
                        codes.Add(Signals.FaultCode(reply.Payload[i], reply.Payload[i + 1]));
            result[label] = new JsonObject { ["codes"] = codes, ["reply"] = Adapter.Describe(reply) };
        }

        if (bus == Bus.Can)
        {
            yield return "0141";
            if (answer is { Status: ReplyStatus.Ok, Payload: { Length: >= 6 } p }) result["tests_in_drive"] = Signals.TestsOfDrive(p[4], p[5]);
        }

        if (!full) yield break;
        var freeze = new JsonObject();
        foreach (var id in FreezeFrame)
        {
            yield return $"02{id}00";
            var reply = answer;
            var entry = new JsonObject { ["reply"] = Adapter.Describe(reply) };
            if (reply.Status == ReplyStatus.Ok && reply.Payload.Length > 3)
            {
                var data = reply.Payload[3..];
                if (id == "02" && data.Length >= 2) entry["code"] = Signals.FaultCode(data[0], data[1]);
                else if (Car!.Standard.FirstOrDefault(s => s.Id == id) is { } signal && data.Length >= signal.Length)
                    entry[signal.Name] = Math.Round(signal.Decode(data), 3);
            }
            freeze[id] = entry;
        }
        result["freeze_frame"] = freeze;
        if (bus != Bus.Can) yield break;
        var tests = new JsonArray();
        result["mode_06"] = tests;
        var monitors = new List<int>();
        for (var start = 0; start <= 0xE0; start += 0x20)
        {
            yield return $"06{start:X2}";
            var bitmap = answer;
            if (bitmap.Status != ReplyStatus.Ok || bitmap.Payload.Length < 6) break;
            var found = Signals.Supported(start, bitmap.Payload.AsSpan(2, 4)).ToList();
            monitors.AddRange(found.Where(m => m % 0x20 != 0));
            if (!found.Contains(start + 0x20)) break;
        }
        foreach (var monitor in monitors)
        {
            var command = $"06{monitor:X2}";
            if (!CommandGuard.IsAllowed(command)) continue;
            yield return command;
            var reply = answer;
            if (reply.Status != ReplyStatus.Ok) { tests.Add($"{command}: {Adapter.Describe(reply)}"); continue; }
            var p = reply.Payload;
            for (var i = 1; i + 9 <= p.Length; i += 9)
                tests.Add(new JsonObject
                {
                    ["monitor"] = p[i].ToString("X2"), ["test"] = p[i + 1].ToString("X2"), ["unit"] = p[i + 2].ToString("X2"),
                    ["value"] = p[i + 3] << 8 | p[i + 4], ["minimum"] = p[i + 5] << 8 | p[i + 6], ["maximum"] = p[i + 7] << 8 | p[i + 8],
                });
        }
    }

    void Arrived(string signal, double value, TimeSpan at)
    {
        latest[signal] = value;
        History.Add(signal, at.TotalSeconds, value);
        summary.Value(signal, at, value);
        if (signal == "engine_speed") battery.Speed(at, value);
        if (signal == "engine_speed" && value > 0)
        {
            engineRan = at;
            engineRanAt = DateTime.UtcNow;
            endSnapshotDone = false;
            idle.CancelAfter(idleLimit);
        }
        first.TryAdd(signal, value);
        if (signal == "on_lpg") fuels.Add(value == 1 ? "LPG" : "petrol");
        if (!arrivals.TryGetValue(signal, out var times)) arrivals[signal] = times = new();
        times.Enqueue(at);
    }

    /// <summary>The same event again only counts up.</summary>
    void Note(string text)
    {
        var at = Math.Round(csv!.Elapsed.TotalSeconds, 1);
        if (events.Count > 0 && events[^1] is JsonObject last && (string?)last["text"] == text)
        {
            last["count"] = ((int?)last["count"] ?? 1) + 1;
            last["last_s"] = at;
        }
        else events.Add(new JsonObject { ["at_s"] = at, ["text"] = text });
    }

    void SaveRoute()
    {
        info["kilometres"] = route.ToJson();
        SaveInfo();
    }

    void SaveInfo()
    {
        // A car radio without its clock starts in the past; the satellites know better.
        if (place?.Invoke() is { } p && p.At - DateTimeOffset.Now is var behind && behind > TimeSpan.FromMinutes(2)) info["clock_behind_s"] = Math.Round(behind.TotalSeconds);
        store.WriteInfo(name, info.ToJsonString(new() { WriteIndented = true }));
    }

    void Report(RecordingState now)
    {
        if (state != now || phases.Count == 0)
        {
            // Shows afterwards where a slow start lost its time.
            if (phases.Count < 200) phases.Add(new JsonObject { ["at_s"] = Math.Round(csv!.Elapsed.TotalSeconds, 1), ["step"] = now.ToString() });
            state = now;
        }
        if (Changed is null) return;
        var elapsed = csv!.Elapsed;
        foreach (var times in arrivals.Values)
            while (times.Count > 0 && times.Peek() < elapsed - RateWindow) times.Dequeue();
        var window = Math.Max(1, Math.Min(RateWindow.TotalSeconds, elapsed.TotalSeconds));
        Changed(new Progress(name, state, elapsed, reconnects, new Dictionary<string, double>(latest),
            arrivals.ToDictionary(a => a.Key, a => a.Value.Count / window),
            summary.Total, summary.Marks.Count, battery.Resting, now == RecordingState.Finished ? summary.Lines() : null, Car, summary.Alerts.All, summary.Warmth.Now));
    }
}
