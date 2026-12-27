using System.Threading.Channels;
using Android.Bluetooth;
using Android.Content;
using Android.Runtime;
using Java.Util;

namespace ObdLogger.App;

/// <summary>Opens the paired adapter over whichever Bluetooth it has.</summary>
static class BluetoothLinks
{
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);

    public static async Task<ILink> OpenAsync(Context context, BluetoothDevice device, CancellationToken ct)
    {
        Exception? problem = null;
        if (device.BondState != Bond.Bonded && device.Type != BluetoothDeviceType.Le) return await OpenUnpairedAsync(context, device, ct);
        if (device.Type != BluetoothDeviceType.Le)
            try { return await ClassicLink.OpenAsync(device, ConnectTimeout, ct); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { problem = e; }
        if (device.Type != BluetoothDeviceType.Classic)
            try { return await LowEnergyLink.OpenAsync(context, device, ConnectTimeout, ct); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { problem = e; }
        throw new LinkLostException($"{device.Name}: {problem?.Message}", problem);
    }

    /// <summary>Pairs first; an adapter that refuses may still talk without it.</summary>
    static async Task<ILink> OpenUnpairedAsync(Context context, BluetoothDevice device, CancellationToken ct)
    {
        var pairing = await AdapterFinder.PairAsync(context, device, ct);
        // Connecting may ask for the code again.
        using var answer = AdapterFinder.Answer(context, device, "1234", out _);
        try { return await ClassicLink.OpenAsync(device, ConnectTimeout, ct, device.BondState == Bond.Bonded); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new LinkLostException(Say.With($"{device.Name}: {e.Message}; pairing: {pairing}"), e);
        }
    }
}

sealed class ClassicLink : ILink
{
    static readonly UUID SerialPort = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;
    readonly BluetoothSocket socket;
    readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();

    public ChannelReader<byte[]> Incoming => incoming.Reader;

    ClassicLink(BluetoothSocket socket)
    {
        this.socket = socket;
        new Thread(Read) { IsBackground = true, Name = "obd-read" }.Start();
    }

    public static async Task<ILink> OpenAsync(BluetoothDevice device, TimeSpan timeout, CancellationToken ct, bool secure = true)
    {
        var socket = (secure ? device.CreateRfcommSocketToServiceRecord(SerialPort) : device.CreateInsecureRfcommSocketToServiceRecord(SerialPort))!;
        try
        {
            await Task.Run(socket.Connect, CancellationToken.None).WaitAsync(timeout, ct);
            return new ClassicLink(socket);
        }
        catch
        {
            // Closing is what ends a connect that is still waiting.
            Close(socket);
            throw;
        }
    }

    void Read()
    {
        var buffer = new byte[1024];
        try
        {
            int count;
            while ((count = socket.InputStream!.Read(buffer, 0, buffer.Length)) > 0)
                incoming.Writer.TryWrite(buffer[..count]);
        }
        catch (Exception) { }
        incoming.Writer.TryComplete();
    }

    public Task WriteAsync(byte[] data) => Task.Run(() =>
    {
        socket.OutputStream!.Write(data, 0, data.Length);
        socket.OutputStream.Flush();
    });

    public void Dispose()
    {
        Close(socket);
        incoming.Writer.TryComplete();
    }

    static void Close(BluetoothSocket socket) { try { socket.Close(); } catch (Exception) { } }
}

sealed class LowEnergyLink : BluetoothGattCallback, ILink
{
    static UUID Short(string id) => UUID.FromString($"0000{id}-0000-1000-8000-00805F9B34FB")!;
    static readonly UUID NotificationSwitch = Short("2902");

    /// <summary>Services ELM327 adapters are known to use; nothing is written anywhere else.</summary>
    static readonly UUID[] Services =
        [Short("FFF0"), Short("FFE0"), Short("18F0"), UUID.FromString("E7810A71-73AE-499D-8C15-FAA9AEF0C3F2")!];

    readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource? written;
    BluetoothGatt? gatt;
    BluetoothGattCharacteristic? output;

    public ChannelReader<byte[]> Incoming => incoming.Reader;

    public static async Task<ILink> OpenAsync(Context context, BluetoothDevice device, TimeSpan timeout, CancellationToken ct)
    {
        var link = new LowEnergyLink();
        try
        {
            link.gatt = device.ConnectGatt(context, false, link, BluetoothTransports.Le);
            await link.ready.Task.WaitAsync(timeout, ct);
            return link;
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    public override void OnConnectionStateChange(BluetoothGatt? g, [GeneratedEnum] GattStatus status, [GeneratedEnum] ProfileState state)
    {
        if (state == ProfileState.Connected && status == GattStatus.Success) g!.DiscoverServices();
        else if (state == ProfileState.Disconnected) Fail(Say.It("the connection ended"));
    }

    public override void OnServicesDiscovered(BluetoothGatt? g, [GeneratedEnum] GattStatus status)
    {
        foreach (var id in Services)
        {
            var all = g!.GetService(id)?.Characteristics;
            var input = all?.FirstOrDefault(c => c.Properties.HasFlag(GattProperty.Notify) || c.Properties.HasFlag(GattProperty.Indicate));
            output = all?.FirstOrDefault(c => c.Properties.HasFlag(GattProperty.Write) || c.Properties.HasFlag(GattProperty.WriteNoResponse));
            var descriptor = input?.GetDescriptor(NotificationSwitch);
            if (descriptor is null || output is null) continue;
            output.WriteType = output.Properties.HasFlag(GattProperty.Write) ? GattWriteType.Default : GattWriteType.NoResponse;
            g.SetCharacteristicNotification(input, true);
            descriptor.SetValue([.. input!.Properties.HasFlag(GattProperty.Notify)
                ? BluetoothGattDescriptor.EnableNotificationValue! : BluetoothGattDescriptor.EnableIndicationValue!]);
            if (g.WriteDescriptor(descriptor)) return;
        }
        Fail(Say.It("the device has no known adapter service"));
    }

    public override void OnDescriptorWrite(BluetoothGatt? g, BluetoothGattDescriptor? d, [GeneratedEnum] GattStatus status)
    {
        if (status == GattStatus.Success) ready.TrySetResult(); else Fail(Say.With($"the adapter refused to send data ({status})"));
    }

    public override void OnCharacteristicChanged(BluetoothGatt? g, BluetoothGattCharacteristic? c)
    {
        if (c?.GetValue() is { Length: > 0 } data) incoming.Writer.TryWrite([.. data]);
    }

    public override void OnCharacteristicWrite(BluetoothGatt? g, BluetoothGattCharacteristic? c, [GeneratedEnum] GattStatus status)
    {
        if (status == GattStatus.Success) written?.TrySetResult();
        else written?.TrySetException(new IOException(Say.With($"writing failed ({status})")));
    }

    public async Task WriteAsync(byte[] data)
    {
        // The guaranteed packet holds 20 bytes and the next one may leave only after the last.
        foreach (var piece in data.Chunk(20))
        {
            written = new(TaskCreationOptions.RunContinuationsAsynchronously);
            output!.SetValue(piece);
            if (!gatt!.WriteCharacteristic(output)) throw new IOException(Say.It("the write was not accepted"));
            await written.Task;
        }
    }

    void Fail(string reason)
    {
        ready.TrySetException(new IOException(reason));
        written?.TrySetException(new IOException(reason));
        incoming.Writer.TryComplete();
    }

    void IDisposable.Dispose() => Close();
    public new void Dispose() => Close();

    void Close()
    {
        Fail(Say.It("closed"));
        try { gatt?.Disconnect(); gatt?.Close(); } catch (Exception) { }
        gatt = null;
    }
}
