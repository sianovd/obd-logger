using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace ObdLogger.Desktop;

/// <summary>The adapter over the Bluetooth of Windows, called directly so that no package is needed.</summary>
static class Bluetooth
{
    const int Family = 32, Stream = 1, Rfcomm = 3;
    static readonly Guid SerialPort = new("00001101-0000-1000-8000-00805F9B34FB");
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    [StructLayout(LayoutKind.Sequential)]
    struct Search { public int Size, Authenticated, Remembered, Unknown, Connected, Inquiry; public byte Timeout; public IntPtr Radio; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Device
    {
        public int Size;
        public ulong Address;
        public uint Class;
        public int Connected, Remembered, Authenticated;
        public long Seen1, Seen2, Used1, Used2;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Address { public ushort Family; public ulong Device; public Guid Service; public uint Port; }

    [DllImport("BluetoothApis.dll", SetLastError = true)] static extern IntPtr BluetoothFindFirstRadio(ref int size, out IntPtr radio);
    [DllImport("BluetoothApis.dll")] static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("BluetoothApis.dll", SetLastError = true)] static extern IntPtr BluetoothFindFirstDevice(ref Search search, ref Device device);
    [DllImport("BluetoothApis.dll", SetLastError = true)] static extern bool BluetoothFindNextDevice(IntPtr find, ref Device device);
    [DllImport("BluetoothApis.dll")] static extern bool BluetoothFindDeviceClose(IntPtr find);
    [DllImport("ws2_32.dll")] static extern int WSAStartup(ushort version, byte[] data);
    [DllImport("ws2_32.dll", SetLastError = true)] static extern IntPtr socket(int family, int type, int protocol);
    [DllImport("ws2_32.dll", SetLastError = true)] static extern int connect(IntPtr socket, ref Address address, int length);
    [DllImport("ws2_32.dll", SetLastError = true)] static extern int send(IntPtr socket, byte[] data, int length, int flags);
    [DllImport("ws2_32.dll", SetLastError = true)] static extern int recv(IntPtr socket, byte[] data, int length, int flags);
    [DllImport("ws2_32.dll")] static extern int closesocket(IntPtr socket);

    static Bluetooth() => WSAStartup(0x0202, new byte[512]);

    /// <summary>Whether this computer has Bluetooth and it is on.</summary>
    public static bool IsOn
    {
        get
        {
            var size = 4;
            var find = BluetoothFindFirstRadio(ref size, out var radio);
            if (find == IntPtr.Zero) return false;
            CloseHandle(radio);
            BluetoothFindRadioClose(find);
            return true;
        }
    }

    public static List<PairedDevice> Paired()
    {
        var found = new List<PairedDevice>();
        var search = new Search { Size = Marshal.SizeOf<Search>(), Authenticated = 1, Remembered = 1 };
        var device = new Device { Size = Marshal.SizeOf<Device>(), Name = "" };
        var find = BluetoothFindFirstDevice(ref search, ref device);
        if (find == IntPtr.Zero) return found;
        do found.Add(new(device.Name, device.Address.ToString("X12")));
        while (BluetoothFindNextDevice(find, ref device));
        BluetoothFindDeviceClose(find);
        return found;
    }

    public static async Task<ILink> OpenAsync(PairedDevice device, CancellationToken ct)
    {
        var handle = socket(Family, Stream, Rfcomm);
        if (handle == new IntPtr(-1)) throw new LinkLostException(Reason());
        var link = new Link(handle);
        try
        {
            // The port is left to Windows, which asks the adapter where its serial service is.
            var address = new Address { Family = Family, Device = Convert.ToUInt64(device.Address, 16), Service = SerialPort };
            await Task.Run(() => { if (connect(handle, ref address, Marshal.SizeOf<Address>()) != 0) throw new LinkLostException(Reason()); }, CancellationToken.None)
                .WaitAsync(ConnectTimeout, ct);
            link.Start();
            return link;
        }
        catch (Exception e)
        {
            // Closing is what ends a connect that is still waiting.
            link.Dispose();
            if (e is TimeoutException) throw new LinkLostException(Say.It("The adapter did not answer in time."), e);
            throw;
        }
    }

    static string Reason() => new Win32Exception(Marshal.GetLastWin32Error()).Message;

    sealed class Link(IntPtr handle) : ILink
    {
        readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
        int closed;
        public ChannelReader<byte[]> Incoming => incoming.Reader;

        public void Start() => new Thread(Read) { IsBackground = true, Name = "obd-read" }.Start();

        void Read()
        {
            var buffer = new byte[1024];
            int count;
            while ((count = recv(handle, buffer, buffer.Length, 0)) > 0) incoming.Writer.TryWrite(buffer[..count]);
            incoming.Writer.TryComplete();
        }

        public Task WriteAsync(byte[] data) => Task.Run(() =>
        {
            for (var sent = 0; sent < data.Length;)
            {
                var count = send(handle, data[sent..], data.Length - sent, 0);
                if (count <= 0) throw new LinkLostException(Reason());
                sent += count;
            }
        });

        public void Dispose()
        {
            // The number of a closed socket may soon belong to another one.
            if (Interlocked.Exchange(ref closed, 1) == 0) closesocket(handle);
            incoming.Writer.TryComplete();
        }
    }
}
