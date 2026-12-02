using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WiiUUnityTools;

/// <summary>Where a console's log comes from. Its events come from any thread.</summary>
internal abstract class LogSource
{
    /// <summary>Text as it arrives, in pieces that needn't end at a line.</summary>
    public event Action<string>? Received;
    /// <summary>What it is doing; false when something is wrong.</summary>
    public event Action<string, bool>? State;

    protected void Got(string text) { if (text.Length > 0) Received?.Invoke(text); }
    protected void Tell(string what, bool ok = true) => State?.Invoke(what, ok);

    public abstract string Name { get; }
    /// <summary>Runs until stopped.</summary>
    public abstract Task RunAsync(CancellationToken stop);
    /// <summary>Whether a command can be sent now.</summary>
    public virtual bool CanSend => false;
    /// <summary>A command for the console; false when it couldn't be sent.</summary>
    public virtual Task<string?> SendAsync(string command) => Task.FromResult<string?>("Commands can't be sent this way.");
}

/// <summary>
/// The console's log from its USB serial cable (CAT-R, CAT-DEV). Through catr's serial service while it runs, which
/// owns the port then; otherwise the port is opened here.
/// </summary>
internal sealed class SerialLog(string? port, int baud) : LogSource
{
    public const int DefaultBaud = 57600;
    // Set by the reading thread, read by SendAsync on the UI thread.
    private volatile FileStream? stream;

    public override string Name => "usb";
    public override bool CanSend => stream is not null || CatR.ServiceRunning;

    /// <summary>The USB serial ports Windows has, as catr lists them.</summary>
    public static List<string> Ports()
    {
        var ports = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key is not null)
                foreach (var name in key.GetValueNames())
                    if (key.GetValue(name) is string com && !Regex.IsMatch(name, @"^\\Device\\(BthModem|Serial)\d+$")) ports.Add(com);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return [.. ports.Distinct().OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)];
    }

    public override async Task RunAsync(CancellationToken stop)
    {
        if (CatR.ServiceRunning) await FromServiceAsync(stop);
        else await Task.Run(() => FromPort(stop), CancellationToken.None);
    }

    private async Task FromServiceAsync(CancellationToken stop)
    {
        long? cursor = null;
        Tell("Through catr's serial service");
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var request = new Dictionary<string, object> { ["op"] = "log" };
                if (cursor is { } at) request["cursor"] = at;
                using var reply = await CatR.AskAsync(request, stop);
                var root = reply.RootElement;
                if (root.TryGetProperty("gap", out var gap) && gap.ValueKind == JsonValueKind.True) Got("\n[some of the log was missed]\n");
                if (root.TryGetProperty("text", out var text)) Got(text.GetString() ?? "");
                if (root.TryGetProperty("cursor", out var next)) cursor = next.GetInt64();
                var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                Tell(error is null ? "Through catr's serial service" : $"catr's serial service: {error}", error is null);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            // A request that timed out is tried again like one that failed.
            catch (Exception e) when (e is IOException or SocketException or JsonException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException or FormatException)
            {
                var why = e is OperationCanceledException ? "timed out" : e.Message;
                Tell(CatR.ServiceRunning ? $"catr's serial service doesn't answer ({why}); trying again" : "catr's serial service stopped. Press Start again to open the port here.", false);
                if (!CatR.ServiceRunning) break;
            }
            try { await Task.Delay(250, stop); } catch (OperationCanceledException) { break; }
        }
    }

    private void FromPort(CancellationToken stop)
    {
        if (string.IsNullOrEmpty(port))
        {
            Tell(Ports().Count == 0 ? "No USB serial port: connect the cable (Device Manager > Ports)." : "Choose the cable's COM port.", false);
            return;
        }
        FileStream open;
        try { stream = open = Open(port, baud); }
        catch (Win32Exception e)
        {
            Tell($"{port} can't be opened: {e.Message}" + (e.NativeErrorCode == 5 ? " Another program is using it (catr's serial service, PuTTY…)." : ""), false);
            return;
        }
        Tell($"{port}, {baud} baud");
        var buffer = new byte[8192];
        var decoder = Encoding.UTF8.GetDecoder();
        var chars = new char[8192 * 2];
        try
        {
            using (stop.Register(() => { try { open.Dispose(); } catch (IOException) { } }))
                while (!stop.IsCancellationRequested)
                {
                    var read = open.Read(buffer, 0, buffer.Length);
                    if (read == 0) continue;     // the time-out: nothing came
                    Got(new string(chars, 0, decoder.GetChars(buffer, 0, read, chars, 0)));
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!stop.IsCancellationRequested) Tell($"{port}: {e.Message}", false);
        }
        finally
        {
            stream = null;
            open.Dispose();
        }
    }

    public override async Task<string?> SendAsync(string command)
    {
        try
        {
            if (stream is { } open)
            {
                var bytes = Encoding.ASCII.GetBytes(command + "\r\n");
                await Task.Run(() => { open.Write(bytes); open.Flush(); });
                return null;
            }
            if (!CatR.ServiceRunning) return "Not connected.";
            // catr's own rules for COS commands apply.
            using var reply = await CatR.AskAsync(new Dictionary<string, object> { ["op"] = "cos", ["command"] = command }, CancellationToken.None);
            return null;
        }
        catch (OperationCanceledException) { return "catr's serial service didn't reply."; }
        catch (Exception e) when (e is IOException or SocketException or JsonException or ObjectDisposedException or UnauthorizedAccessException) { return e.Message; }
    }

    // ------------------------------------------------------------ the port, as catr's winserial opens it

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, Baud, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits;
        public byte Xon, Xoff, Error, Eof, Event;
        public ushort Reserved1;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle file, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle file, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle file, uint[] timeouts);

    private static FileStream Open(string port, int baud)
    {
        var handle = CreateFileW(@"\\.\" + port, 0xC0000000, 0, 0, 3, 0, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var dcb = new Dcb { Length = (uint)Marshal.SizeOf<Dcb>() };
        if (!GetCommState(handle, ref dcb)) Fail(handle);
        dcb.Baud = (uint)baud;
        dcb.Flags = 1 | 1 << 4 | 1 << 12;       // binary, DTR and RTS on
        (dcb.ByteSize, dcb.Parity, dcb.StopBits) = (8, 0, 0);
        if (!SetCommState(handle, ref dcb)) Fail(handle);
        // A read waits up to 200 ms for its first byte, then returns what is there.
        if (!SetCommTimeouts(handle, [uint.MaxValue, uint.MaxValue, 200, 0, 2000])) Fail(handle);
        return new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: false);

        static void Fail(SafeFileHandle handle)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
    }
}

/// <summary>
/// The console's log over the network, from the Aroma Base Plugin (Debug > logging and shell access via TCP): the
/// PC calls out on UDP 4445 until the console connects to TCP 7965, and a zero byte every second keeps it connected.
/// </summary>
internal sealed class TcpLog : LogSource
{
    public const int TcpPort = 7965, BeaconPort = 4445;
    private static readonly byte[] Beacon = "WIIU_TCP_SYSLOG_BEACON_V1"u8.ToArray();
    private volatile Socket? client;

    public override string Name => "tcp";
    public override bool CanSend => client is not null;

    public override async Task RunAsync(CancellationToken stop)
    {
        using var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            server.Bind(new IPEndPoint(IPAddress.Any, TcpPort));
            server.Listen(1);
        }
        catch (SocketException e)
        {
            Tell($"TCP {TcpPort} can't be used: {e.Message}", false);
            return;
        }
        var beacon = Task.Run(() => BeaconAsync(stop), CancellationToken.None);
        Tell($"Waiting for the console (TCP {TcpPort}, calling on UDP {BeaconPort})");
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Socket accepted;
                try { accepted = await server.AcceptAsync(stop); }
                catch (OperationCanceledException) { break; }
                using (accepted)
                {
                    client = accepted;
                    var from = (accepted.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "the console";
                    Tell($"Connected to {from}");
                    Got($"\n[connected to {from}]\n");
                    await ReadAsync(accepted, stop);
                    client = null;
                    if (!stop.IsCancellationRequested)
                    {
                        Got($"\n[disconnected from {from}]\n");
                        Tell($"Disconnected from {from}. Waiting for the console again");
                    }
                }
            }
        }
        finally
        {
            client = null;
            await beacon;
        }
    }

    private async Task ReadAsync(Socket socket, CancellationToken stop)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var heartbeat = HeartbeatAsync(socket, linked.Token);
        var buffer = new byte[4096];
        var decoder = Encoding.UTF8.GetDecoder();
        var chars = new char[8192];
        try
        {
            while (true)
            {
                var read = await socket.ReceiveAsync(buffer, linked.Token);
                if (read == 0) break;
                var text = new string(chars, 0, decoder.GetChars(buffer, 0, read, chars, 0)).Replace("\0", "");
                Got(text);
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            linked.Cancel();
            await heartbeat;
        }
    }

    private static async Task HeartbeatAsync(Socket socket, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(1000, stop);
                await socket.SendAsync(new byte[1], stop);
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task BeaconAsync(CancellationToken stop)
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        while (!stop.IsCancellationRequested)
        {
            if (client is null)
                foreach (var to in Broadcasts())
                {
                    try { await udp.SendAsync(Beacon, new IPEndPoint(to, BeaconPort), stop); }
                    catch (Exception e) when (e is SocketException or OperationCanceledException) { }
                }
            try { await Task.Delay(500, stop); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Everyone, and each network's own broadcast address: a console cabled to the PC can be on a network of its own.</summary>
    private static IEnumerable<IPAddress> Broadcasts()
    {
        var all = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                foreach (var address in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask is not null))
                {
                    var ip = address.Address.GetAddressBytes();
                    var mask = address.IPv4Mask.GetAddressBytes();
                    all.Add(new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray()));
                }
        }
        catch (NetworkInformationException) { }
        return all.Distinct();
    }

    public override async Task<string?> SendAsync(string command)
    {
        if (client is not { } socket) return "Not connected.";
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(command + "\r\n"));
            return null;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { return e.Message; }
    }
}
