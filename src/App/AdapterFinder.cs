using Android.Bluetooth;
using Android.Content;

namespace ObdLogger.App;

/// <summary>
/// Finds and pairs the adapter where the owner cannot do it himself: a car radio hides the pairing
/// or answers the adapter with its own code. By itself only up to Android 11; elsewhere from the page of adapters.
/// </summary>
static class AdapterFinder
{
    /// <summary>Codes ELM327 adapters ship with, the usual one first.</summary>
    static readonly string[] Codes = ["1234", "0000", "1111", "6789"];

    public static bool Needed => !OperatingSystem.IsAndroidVersionAtLeast(31);

    /// <summary>Named Bluetooth devices around, for as long as one search lasts.</summary>
    /// <param name="each">Told about every one; without it the search ends with the first adapter.</param>
    public static async Task<List<PairedDevice>> SearchAsync(Context context, BluetoothAdapter bluetooth, CancellationToken ct, Action<PairedDevice>? each = null)
    {
        var found = new Dictionary<string, PairedDevice>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new Listener(intent =>
        {
            if (intent.Action == BluetoothAdapter.ActionDiscoveryFinished) done.TrySetResult();
            else if (Device(intent) is { Address: { } address } device && (intent.GetStringExtra(BluetoothDevice.ExtraName) ?? device.Name) is { } name)
            {
                lock (found) found[address] = new(name, address);
                if (each is not null) each(new(name, address));
                else if (AdapterChoice.Candidates([new(name, address)], null).Count > 0) done.TrySetResult();
            }
            return false;
        });
        context.RegisterReceiver(listener, Filter(BluetoothDevice.ActionFound, BluetoothDevice.ActionNameChanged, BluetoothAdapter.ActionDiscoveryFinished));
        try
        {
            bluetooth.CancelDiscovery();
            if (!bluetooth.StartDiscovery()) throw new LinkLostException(Say.It("the Bluetooth search cannot be started"));
            try { await done.Task.WaitAsync(TimeSpan.FromSeconds(20), ct); } catch (TimeoutException) { }
        }
        finally
        {
            // A running search slows down or breaks the connection that follows.
            bluetooth.CancelDiscovery();
            context.UnregisterReceiver(listener);
        }
        lock (found) return [.. found.Values];
    }

    /// <summary>Tries the known codes; says how each ended, for the record of the connecting.</summary>
    public static async Task<string> PairAsync(Context context, BluetoothDevice device, CancellationToken ct)
    {
        var story = new List<string>();
        foreach (var code in Codes)
        {
            if (device.BondState == Bond.Bonded) break;
            using var answer = Answer(context, device, code, out var ended);
            try
            {
                if (!device.CreateBond()) { story.Add(Say.It("pairing cannot be started")); break; }
                var how = await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
                story.Add($"{code}: {how}{(answer.Asked ? "" : Say.It(", it did not ask for the code"))}");
            }
            catch (TimeoutException) { story.Add(Say.With($"{code}: no reply")); }
            await Task.Delay(1000, ct);
        }
        return string.Join("; ", story);
    }

    /// <summary>Answers the adapter's question for the code until disposed.</summary>
    public static CodeAnswer Answer(Context context, BluetoothDevice device, string code, out TaskCompletionSource<string> ended)
    {
        var over = ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new CodeAnswer(context);
        answer.Listen(new Listener(intent =>
        {
            if (Device(intent)?.Address != device.Address) return false;
            if (intent.Action == BluetoothDevice.ActionPairingRequest)
            {
                answer.Asked = true;
                return device.SetPin(System.Text.Encoding.ASCII.GetBytes(code));
            }
            var state = (Bond)intent.GetIntExtra(BluetoothDevice.ExtraBondState, 0);
            if (state == Bond.Bonded) over.TrySetResult(Say.It("paired successfully"));
            else if (state == Bond.None) over.TrySetResult(Say.With($"refused ({intent.GetIntExtra("android.bluetooth.device.extra.REASON", 0)})"));
            return false;
        }), Filter(BluetoothDevice.ActionPairingRequest, BluetoothDevice.ActionBondStateChanged));
        return answer;
    }

#pragma warning disable CA1422 // The call that replaced it came with Android 13.
    static BluetoothDevice? Device(Intent intent) => intent.GetParcelableExtra(BluetoothDevice.ExtraDevice) as BluetoothDevice;
#pragma warning restore CA1422

    static IntentFilter Filter(params string[] actions)
    {
        // First in line, so that the radio's own code is not the one that answers.
        var filter = new IntentFilter { Priority = int.MaxValue };
        foreach (var a in actions) filter.AddAction(a);
        return filter;
    }

    public sealed class CodeAnswer(Context context) : IDisposable
    {
        Listener? listener;
        public bool Asked { get; set; }
        public void Listen(Listener l, IntentFilter filter) => context.RegisterReceiver(listener = l, filter);
        public void Dispose() { if (listener is { } l) { listener = null; context.UnregisterReceiver(l); } }
    }

    /// <summary>True from the handler ends the message here, so nobody else answers it.</summary>
    public sealed class Listener(Func<Intent, bool> handle) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent is not null && handle(intent) && IsOrderedBroadcast) InvokeAbortBroadcast();
        }
    }
}
