using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ObdLogger;

public interface IRecordingStore
{
    Stream CreateCsv(string name);
    /// <summary>Replaces the whole side file.</summary>
    void WriteInfo(string name, string json);
}

/// <summary>Connecting: no adapter yet. Preparing: the adapter answers. WaitingForCar: the car does not,
/// usually with the ignition off. Checking: the car answers and its values are being found.</summary>
public enum RecordingState { Connecting, Preparing, WaitingForCar, Checking, Recording, Finishing, Finished }

public sealed record Progress(
    string Name, RecordingState State, TimeSpan Elapsed, int Reconnects,
    IReadOnlyDictionary<string, double> Latest, IReadOnlyDictionary<string, double> PerSecond,
    int Misfires = 0, int Marks = 0, double? RestingVolts = null, IReadOnlyList<string>? Summary = null, CarProfile? Car = null);

/// <summary>One recording from Start to Stop, or until the engine has not run for the idle limit (10 minutes).
/// A lost connection leaves a marked gap in the same file.</summary>
public sealed class Recording(
    Func<CancellationToken, Task<ILink>> connect, IRecordingStore store, Func<string> adapterName, Func<CancellationToken, Task<JsonObject>> weather,
    Garage garage, TimeSpan? idleLimit = null, Func<Place?>? place = null)
{
    /// <summary>The file is opened before the car answers, so its name cannot say which car it is.</summary>
    public const string NamePrefix = "jizda-";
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
    readonly JsonArray phases = new();
    Choice choice = Choice.Nothing;
    string? protocol;
    List<Job>? jobs;
    List<Job> extras = [];
    int nextExtra;
    TimeSpan extraDue, requestTime = TimeSpan.FromMilliseconds(120);
    CsvLog? csv;
    string name = "";
    int request, reconnects;
    bool startSnapshotDone, endSnapshotDone, disconnected;
    TimeSpan? engineRan;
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

    public async Task RunAsync(CancellationToken stopPressed)
    {
        // A forgotten Stop must not keep the phone reconnecting for hours.
        using var ending = idle = CancellationTokenSource.CreateLinkedTokenSource(stopPressed);
        idle.CancelAfter(idleLimit);
        var stop = idle.Token;
        var started = DateTime.Now;
        name = $"{NamePrefix}{started:yyyy-MM-dd_HH-mm-ss}";
        using (csv = new CsvLog(store.CreateCsv(name), name))
        {
            info["session_id"] = name;
            info["zacatek"] = started.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
            info["udalosti"] = events;
            info["pripojovani"] = phases;
            SaveInfo();

            using var weatherStop = new CancellationTokenSource();
            var weatherTask = FindWeatherAsync(weatherStop.Token);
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
                        Note($"spojeni ztraceno: {e.Message}");
                        // One row marks the whole gap, however many tries it takes.
                        if (!disconnected) csv!.Write(csv!.Elapsed, ++request, "", "spojeni", null, "", "disconnected", "");
                        disconnected = true;
                        csv!.Flush();
                        reconnects++;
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
                info["ukonceni"] = stopPressed.IsCancellationRequested ? "Stop" : "samo, motor delsi dobu nebezel";
                if (elm is not null && startSnapshotDone && !endSnapshotDone)
                {
                    using var limit = new CancellationTokenSource(FinishLimit);
                    try { info["stav_na_konci"] = await SnapshotAsync(elm, limit.Token); }
                    catch (Exception e) when (e is LinkLostException or OperationCanceledException)
                    { Note($"zaverecne cteni neuplne: {e.Message}"); }
                }
                link?.Dispose();
                info["adapter"] = adapterName();
                // Read from the car, so nobody has to fill anything in before starting.
                info["palivo"] = fuels.Count == 0 ? Car?.Fuels.Count == 1 ? Car.Fuels[0] : "nezjisteno" : string.Join(" a ", fuels.Order(StringComparer.Ordinal));
                info["chladivo_na_zacatku_C"] = first.TryGetValue("chladivo", out var coolant) ? coolant : null;
                info["vzduch_na_zacatku_C"] = first.TryGetValue("nasavany_vzduch", out var air) ? air : null;
                info["baterie"] = battery.Summary();
                WriteMarks();
                route.Finish(csv!.Elapsed);
                info["kilometry"] = route.ToJson();
                if (route.Range() is { } km) summary.Mileage(km.From, km.To);
                summary.Battery(battery.LowestAtStart, battery.Charging, battery.Resting);
                if (Codes("stav_na_zacatku") is { } before && Codes("stav_na_konci") is { } after) summary.Codes(before, after);
                info["shrnuti"] = summary.ToJson();
                info["delka_s"] = Math.Round(csv!.Elapsed.TotalSeconds, 1);
                info["pocet_obnoveni_spojeni"] = reconnects;
                SaveInfo();
                csv!.Flush();
                // Everything from the car is saved by now; the weather gets a moment more.
                weatherStop.CancelAfter(TimeSpan.FromSeconds(3));
                await Task.WhenAny(weatherTask, Task.Delay(TimeSpan.FromSeconds(5)));
                info["pocasi"] = weatherTask.IsCompleted ? await weatherTask : new JsonObject { ["stav"] = "nezjisteno vcas" };
                SaveInfo();
                Report(RecordingState.Finished);
            }
        }
    }

    /// <summary>Never fails: a missing weather report must not touch the recording.</summary>
    async Task<JsonObject> FindWeatherAsync(CancellationToken ct)
    {
        try { return await weather(ct); }
        catch (Exception e) { return new JsonObject { ["stav"] = $"nezjisteno: {e.Message}" }; }
    }

    async Task PrepareAsync(ElmChannel elm, CancellationToken stop)
    {
        IReadOnlyList<string> expected = protocol is null ? garage.Expected.Protocols : [protocol];
        info["adapter_verze"] = await Adapter.SetUpAsync(elm, expected[0], stop);
        Report(RecordingState.WaitingForCar);
        (protocol, var first) = await Adapter.WaitForCarAsync(elm, expected, Car is null ? garage.OtherProtocols : [], async () =>
        {
            // A silent unit before the first start means the ignition is off.
            if (startSnapshotDone || (await Adapter.VoltageAsync(elm, stop)).Volts is not { } volts) return;
            battery.Rest(volts);
            latest["napeti_adapteru"] = volts;
            Report(RecordingState.WaitingForCar);
        }, stop);
        if (Car is null) Meet(first);
        Report(RecordingState.Checking);
        jobs ??= await FindJobsAsync(elm, first, stop);
        if (!startSnapshotDone)
        {
            if (Car!.IdentRequest is { } ident) info[$"jednotka_{ident}"] = Adapter.Describe(await Adapter.AskAsync(elm, ident, stop));
            info["stav_na_zacatku"] = await SnapshotAsync(elm, stop);
            startSnapshotDone = true;
        }
        SaveInfo();
        Report(RecordingState.Recording);
    }

    void Meet(ElmReply first)
    {
        Print = Garage.PrintOf(protocol!, first);
        Car = garage.Recognize(protocol!, Print);
        choice = garage.ChoiceFor(Car);
        info["auto"] = Car.Name;
        info["profil"] = new JsonArray([.. Car.Layers.Select(l => (JsonNode)l)]);
        info["protokol"] = protocol;
        info["otisk"] = Print;
        foreach (var (key, text) in Car.Remarks) info[key] = text;
    }

    async Task<List<Job>> FindJobsAsync(ElmChannel elm, ElmReply first, CancellationToken stop)
    {
        var bitmaps = new List<string>();
        var supported = await Adapter.SupportedAsync(elm, first, 0x40, bitmaps, stop);
        info["mapy_hodnot"] = new JsonArray([.. bitmaps.Select(b => (JsonNode)b)]);
        var main = Car!.Standard.Where(s => !choice.Skipped.Contains("01" + s.Id)).ToList();

        var missing = new JsonArray();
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
                Note($"spojeny dotaz {command} neprosel, cte se po jedne hodnote");
            }
            found.AddRange(group.Select(s => new Job(Signals.StandardCommand([s]), [s], s.Speed)));
        }

        var others = Car.Makers.Where(s => !choice.Skipped.Contains(s.Id)).Concat(choice.Extra.Select(v =>
            // Among the many extra values its turn would come only once in several kilometres.
            v.Id == RouteLog.Odometer ? v.ToSignal() with { Speed = Speed.Slow } : v.ToSignal()));
        foreach (var signal in others)
        {
            if (!signal.IsMakers)
            {
                if (supported.Contains(signal.Id)) found.Add(new Job(Signals.StandardCommand([signal]), [signal], signal.Speed));
                else missing.Add($"{signal.Id} {signal.Name}");
                continue;
            }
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
        info["ctene_hodnoty"] = new JsonArray([.. found.SelectMany(j => j.Signals).Select(s => (JsonNode)$"{s.Id} {s.Name}")]);
        info["nepodporovane_hodnoty"] = missing;
        await SpeedUpAsync(elm, found, stop);
        extras = [.. found.Where(j => j.Speed == Speed.Extra)];
        found.RemoveAll(j => j.Speed == Speed.Extra);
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
        info["rychlost_dotazu_ms"] = new JsonObject { ["bezne"] = plain?.TotalMilliseconds, ["s_poctem_odpovedi"] = counted?.TotalMilliseconds };
        if (plain is { } usual) requestTime = usual;
        if (counted is not { } quick || plain is { } p && quick >= p) return;
        requestTime = quick;
        foreach (var job in found)
        {
            if (Shorter(job) is not { } shorter) continue;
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
                return job.Signals[0].Length <= 4 && CommandGuard.IsAllowed(job.Command + "1") ? job.Command + "1" : null;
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

        while (!stop.IsCancellationRequested)
        {
            var now = csv!.Elapsed;
            if (now >= nextVoltage)
            {
                // Often while the engine stands: the dip under the starter lasts about a second.
                nextVoltage = now + (latest.GetValueOrDefault("otacky") > BatteryWatch.RunningSpeed ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(300));
                await ReadAdapterVoltageAsync(elm, stop);
            }

            WriteMarks();
            if (extras.Count > 0 && now >= extraDue)
            {
                // The owner's extra values take a tenth of the time, so the main ones stay dense.
                extraDue = now + requestTime * 10;
                var extra = extras[nextExtra++ % extras.Count];
                var answer = await Adapter.AskAsync(elm, extra.Command, stop);
                Record(extra, answer);
                if (answer.Status == ReplyStatus.AdapterReset) throw new LinkLostException("The adapter restarted (voltage dip).");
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
            if (engineRan is { } ran && !endSnapshotDone && csv!.Elapsed - ran > EngineStopped && latest["otacky"] == 0)
            {
                info["stav_na_konci"] = await SnapshotAsync(elm, stop);
                endSnapshotDone = true;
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
            csv!.Write(at, ++request, "", "poznamka", 1, "", "ok", "");
            History.Add("poznamka", at.TotalSeconds, 1);
            summary.Mark(at);
        }
    }

    string[]? Codes(string snapshot) =>
        info[snapshot]?["chyby_ulozene"]?["kody"] is JsonArray codes ? [.. codes.Select(c => (string)c!)] : null;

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
        foreach (var signal in job.Signals)
        {
            double? value = values is not null && values.TryGetValue(signal.Id, out var v) ? v : null;
            csv!.Write(at, request, signal.Id, signal.Name, value, signal.Unit, value is null ? failure : "ok", reply.Raw);
            if (value is null) continue;
            Arrived(signal.Name, value.Value, at);
            if (signal.Id == "0D" && route.Speed(at, value.Value) || signal.Id == RouteLog.Odometer && route.Total(at, value.Value)) SaveRoute();
        }
        return values is { Count: > 0 };
    }

    async Task ReadAdapterVoltageAsync(ElmChannel elm, CancellationToken stop)
    {
        var (value, text) = await Adapter.VoltageAsync(elm, stop);
        csv!.Write(csv!.Elapsed, ++request, "ATRV", "napeti_adapteru", value, "V", value is null ? "parse_error" : "ok", text);
        if (value is not null) Arrived("napeti_adapteru", value.Value, csv!.Elapsed);
        if (value is not null) battery.Voltage(csv!.Elapsed, value.Value);
        if (battery.LowestAtStart is { } lowest) latest["napeti_pri_startu"] = lowest;
    }

    /// <summary>Fault codes, the freeze frame and the stored self-tests; all of it is only read.</summary>
    async Task<JsonObject> SnapshotAsync(ElmChannel elm, CancellationToken stop)
    {
        var result = new JsonObject { ["cas_s"] = Math.Round(csv!.Elapsed.TotalSeconds, 1), ["km_celkem"] = route.Mileage };
        foreach (var (command, label) in new[] { ("03", "chyby_ulozene"), ("07", "chyby_cekajici"), ("0A", "chyby_trvale") })
        {
            // Lasting codes and today's form of the self-tests are younger than the K-Line.
            if (command == "0A" && elm.Bus == Bus.KLine) continue;
            var reply = await Adapter.AskAsync(elm, command, stop);
            var codes = new JsonArray();
            if (reply.Status == ReplyStatus.Ok)
                for (var i = 2; i + 1 < reply.Payload.Length; i += 2)
                    if (reply.Payload[i] != 0 || reply.Payload[i + 1] != 0)
                        codes.Add(Signals.FaultCode(reply.Payload[i], reply.Payload[i + 1]));
            result[label] = new JsonObject { ["kody"] = codes, ["odpoved"] = Adapter.Describe(reply) };
        }

        var freeze = new JsonObject();
        foreach (var id in FreezeFrame)
        {
            var reply = await Adapter.AskAsync(elm, $"02{id}00", stop);
            var entry = new JsonObject { ["odpoved"] = Adapter.Describe(reply) };
            if (reply.Status == ReplyStatus.Ok && reply.Payload.Length > 3)
            {
                var data = reply.Payload[3..];
                if (id == "02" && data.Length >= 2) entry["kod"] = Signals.FaultCode(data[0], data[1]);
                else if (Car!.Standard.FirstOrDefault(s => s.Id == id) is { } signal && data.Length >= signal.Length)
                    entry[signal.Name] = Math.Round(signal.Decode(data), 3);
            }
            freeze[id] = entry;
        }
        result["freeze_frame"] = freeze;
        if (elm.Bus == Bus.Can) result["mode_06"] = await SelfTestsAsync(elm, stop);
        return result;
    }

    async Task<JsonArray> SelfTestsAsync(ElmChannel elm, CancellationToken stop)
    {
        var result = new JsonArray();
        var monitors = new List<int>();
        for (var start = 0; start <= 0xE0; start += 0x20)
        {
            var bitmap = await Adapter.AskAsync(elm, $"06{start:X2}", stop);
            if (bitmap.Status != ReplyStatus.Ok || bitmap.Payload.Length < 6) break;
            var found = Signals.Supported(start, bitmap.Payload.AsSpan(2, 4)).ToList();
            monitors.AddRange(found.Where(m => m % 0x20 != 0));
            if (!found.Contains(start + 0x20)) break;
        }
        foreach (var monitor in monitors)
        {
            var command = $"06{monitor:X2}";
            if (!CommandGuard.IsAllowed(command)) continue;
            var reply = await Adapter.AskAsync(elm, command, stop);
            if (reply.Status != ReplyStatus.Ok) { result.Add($"{command}: {Adapter.Describe(reply)}"); continue; }
            var p = reply.Payload;
            for (var i = 1; i + 9 <= p.Length; i += 9)
                result.Add(new JsonObject
                {
                    ["monitor"] = p[i].ToString("X2"), ["test"] = p[i + 1].ToString("X2"), ["jednotka"] = p[i + 2].ToString("X2"),
                    ["hodnota"] = p[i + 3] << 8 | p[i + 4], ["minimum"] = p[i + 5] << 8 | p[i + 6], ["maximum"] = p[i + 7] << 8 | p[i + 8],
                });
        }
        return result;
    }

    void Arrived(string signal, double value, TimeSpan at)
    {
        latest[signal] = value;
        History.Add(signal, at.TotalSeconds, value);
        summary.Value(signal, at, value);
        if (signal == "otacky") battery.Speed(at, value);
        if (signal == "otacky" && value > 0)
        {
            engineRan = at;
            endSnapshotDone = false;
            idle.CancelAfter(idleLimit);
        }
        first.TryAdd(signal, value);
        if (signal == "jede_na_lpg") fuels.Add(value == 1 ? "LPG" : "benzin");
        if (!arrivals.TryGetValue(signal, out var times)) arrivals[signal] = times = new();
        times.Enqueue(at);
    }

    /// <summary>The same event again only counts up.</summary>
    void Note(string text)
    {
        var at = Math.Round(csv!.Elapsed.TotalSeconds, 1);
        if (events.Count > 0 && events[^1] is JsonObject last && (string?)last["text"] == text)
        {
            last["pocet"] = ((int?)last["pocet"] ?? 1) + 1;
            last["naposledy_s"] = at;
        }
        else events.Add(new JsonObject { ["cas_s"] = at, ["text"] = text });
    }

    void SaveRoute()
    {
        info["kilometry"] = route.ToJson();
        SaveInfo();
    }

    void SaveInfo() => store.WriteInfo(name, info.ToJsonString(new() { WriteIndented = true }));

    void Report(RecordingState now)
    {
        if (state != now || phases.Count == 0)
        {
            // Shows afterwards where a slow start lost its time.
            if (phases.Count < 200) phases.Add(new JsonObject { ["cas_s"] = Math.Round(csv!.Elapsed.TotalSeconds, 1), ["krok"] = now.ToString() });
            state = now;
        }
        if (Changed is null) return;
        var elapsed = csv!.Elapsed;
        foreach (var times in arrivals.Values)
            while (times.Count > 0 && times.Peek() < elapsed - RateWindow) times.Dequeue();
        var window = Math.Max(1, Math.Min(RateWindow.TotalSeconds, elapsed.TotalSeconds));
        Changed(new Progress(name, state, elapsed, reconnects, new Dictionary<string, double>(latest),
            arrivals.ToDictionary(a => a.Key, a => a.Value.Count / window),
            summary.Total, summary.Marks.Count, battery.Resting, now == RecordingState.Finished ? summary.Lines() : null, Car));
    }
}
