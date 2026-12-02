using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>
/// Stands between the Unity Editor and a Wii U player. The player writes the message IDs as big-endian words and the
/// Editor expects little-endian ones; Unity converts everything else itself. So only the IDs are turned around, and
/// damaged frames, which would crash the Editor, are left out.
/// </summary>
internal sealed class ProfilerRelay : IDisposable
{
    private const string OwnName = "via relay";

    private readonly string saveFolder;
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly List<Socket> sockets = [];
    private Socket? listener;
    private Socket? announcements;
    private System.Threading.Timer? timer;
    private Dictionary<string, string>? player;     // as it announces itself
    private IPAddress? playerAddress;
    private long heard;         // when it last did
    private ProfilerRecorder? recorder;
    private bool save;
    private int connected;
    private long frames, badFrames, logs, bytes;

    public ProfilerRelay(string saveFolder) => this.saveFolder = saveFolder;

    // The Editor tries the ports from 55000 to 55511 on the address it's given.
    internal int FirstEditorPort { get; } = 55000;
    internal const int EditorPorts = 512;
    /// <summary>The one it has: the first that Windows lets it have.</summary>
    public int EditorPort { get; private set; }
    /// <summary>Where players and the Editor announce themselves to each other.</summary>
    internal int AnnouncePort { get; } = 54997;
    // How long a player that has gone quiet is kept before another one is taken instead.
    private const int OtherAfterMs = 10000;

    /// <summary>What happens, and the player's log lines.</summary>
    public ConcurrentQueue<string> Lines { get; } = new();
    /// <summary>The frames since they were last taken. Only the newest are kept.</summary>
    public ConcurrentQueue<ProfilerFrame> Newest { get; } = new();
    /// <summary>The Wii U player that announced itself.</summary>
    public IPEndPoint? Player
    {
        get
        {
            lock (gate)
            {
                return playerAddress is not null && player is not null ? new IPEndPoint(playerAddress, int.Parse(player["Port"], CultureInfo.InvariantCulture)) : null;
            }
        }
    }
    public bool Connected => Volatile.Read(ref connected) > 0;
    public long Frames => Interlocked.Read(ref frames);
    public long BadFrames => Interlocked.Read(ref badFrames);
    public long Logs => Interlocked.Read(ref logs);
    public long Bytes => Interlocked.Read(ref bytes);
    public (string Folder, long Bytes)? Recording { get { lock (gate) return recorder is { } r ? (r.Folder, r.Bytes) : null; } }

    /// <summary>Whether the messages are saved. Can change at any time.</summary>
    public bool Save
    {
        get { lock (gate) return save; }
        set
        {
            lock (gate)
            {
                save = value;
                if (!value) CloseRecorder();
            }
        }
    }

    /// <exception cref="SocketException">The Editor's port or that of the announcements can't be used.</exception>
    public void Start()
    {
        listener = ListenForEditor();
        try
        {
            announcements = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false, EnableBroadcast = true, ReceiveTimeout = 1000 };
            announcements.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);     // the Editor listens there too
            announcements.IOControl(unchecked((int)0x9800000C), [0], null);      // a port that doesn't answer isn't an error
            announcements.Bind(new IPEndPoint(IPAddress.Any, AnnouncePort));
        }
        catch (SocketException)
        {
            announcements?.Dispose();
            listener.Dispose();
            throw;
        }
        timer = new System.Threading.Timer(_ => Tick(), null, 5000, 5000);
        Background(Accept);
        Background(Announce);
        Put(EditorPort == FirstEditorPort ? "Waiting for the Wii U and the Editor." : $"Waiting for the Wii U and the Editor. Windows doesn't let anything use port {FirstEditorPort} now, so it's {EditorPort}.");
    }

    // Hyper-V, WSL and Docker have Windows keep ranges of ports, which can begin at 55000 and change with each start.
    private Socket ListenForEditor()
    {
        SocketException? first = null;
        for (var port = FirstEditorPort; port < FirstEditorPort + EditorPorts; port++)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                socket.Listen(4);
                EditorPort = port;
                return socket;
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.AccessDenied or SocketError.AddressAlreadyInUse)
            {
                socket.Dispose();
                first ??= e;
            }
        }
        throw first!;
    }

    private void Background(Action work) => new Thread(() =>
    {
        try { work(); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException) { if (!stop.IsCancellationRequested) Put(e.Message); }
    }) { IsBackground = true }.Start();

    private void Put(string line) => Lines.Enqueue($"{DateTime.Now:HH:mm:ss}  {line}");
    /// <summary>A line of the page's own in the log.</summary>
    internal void Say(string line) => Put(line);

    private void Tick()
    {
        lock (gate)
        {
            if (recorder is null) return;
            try
            {
                recorder.Flush();
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(saveFolder))!).AvailableFreeSpace >= 1L << 30) return;
                Put("Less than 1 GB is free, so nothing more is saved.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Put($"Saving stopped: {e.Message}"); }
            save = false;
            CloseRecorder();
        }
    }

    private void CloseRecorder()
    {
        if (recorder is null) return;
        try { recorder.Dispose(); }
        catch (IOException e) { Put($"The end of the recording is missing: {e.Message}"); }
        Put($"Saved in {recorder.Folder}");
        recorder = null;
    }

    private void Record(bool fromPlayer, DateTime sent, double sendMs, ReadOnlySpan<byte> message)
    {
        lock (gate)
        {
            if (!save || stop.IsCancellationRequested) return;
            try
            {
                if (recorder is null)
                {
                    recorder = new ProfilerRecorder(saveFolder, sent);
                    Put($"Saving in {recorder.Folder}");
                }
                recorder.Write(fromPlayer, sent, sendMs, message);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Put($"Saving stopped: {e.Message}");
                save = false;
                CloseRecorder();
            }
        }
    }

    // ------------------------------------------------------------ finding each other

    private void Announce()
    {
        var buffer = new byte[4096];
        var clock = Stopwatch.StartNew();
        var said = TimeSpan.FromSeconds(-9);
        var others = new HashSet<IPAddress>();
        while (!stop.IsCancellationRequested)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            try
            {
                var length = announcements!.ReceiveFrom(buffer, ref from);
                Heard(Encoding.Latin1.GetString(buffer, 0, length), ((IPEndPoint)from).Address, others);
            }
            catch (SocketException) when (!stop.IsCancellationRequested) { }        // nothing for a second, or one that was too long

            // Once a second at most: this one is heard here too, and answering each would flood the network and the Wii U.
            if (clock.Elapsed - said < TimeSpan.FromSeconds(1)) continue;
            Dictionary<string, string>? known;
            lock (gate) known = player;
            if (known is null) continue;
            said = clock.Elapsed;
            long Number(string name, long otherwise) => known.TryGetValue(name, out var v) && long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : otherwise;
            // Flag 1 asks the Editor to connect by itself.
            var text = string.Create(CultureInfo.InvariantCulture, $"[IP] 127.0.0.1 [Port] {EditorPort} [Flags] {Number("Flags", 2) | 1} [Guid] {(Number("Guid", 0) + 1) & 0x7FFFFFFF} " +
                $"[EditorId] {known.GetValueOrDefault("EditorId", "0")} [Version] {known.GetValueOrDefault("Version", "0")} [Id] WiiUPlayer {OwnName}(127.0.0.1) [Debug] {known.GetValueOrDefault("Debug", "0")}\0");
            try { announcements!.SendTo(Encoding.Latin1.GetBytes(text), new IPEndPoint(IPAddress.Broadcast, AnnouncePort)); }
            catch (SocketException) when (!stop.IsCancellationRequested) { }
        }
    }

    private void Heard(string text, IPAddress from, HashSet<IPAddress> others)
    {
        if (text.Contains(OwnName, StringComparison.Ordinal)) return;
        var fields = new Dictionary<string, string>();
        foreach (Match match in Regex.Matches(text.TrimEnd('\0'), @"\[(\w+)\] ?([^\[]*?) ?(?=\[|$)")) fields[match.Groups[1].Value] = match.Groups[2].Value;
        if (!fields.TryGetValue("Port", out var port) || !ushort.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0) return;
        // Not "WiiUPlayer(…)" alone: a Wii U that calls itself something else must be found too.
        if (Regex.IsMatch(fields.GetValueOrDefault("Id", ""), "^(Windows|OSX|Linux|Android|iPhone|iOS|tvOS|WebGL|WSA|Metro|PS|Xbox|Tizen|SamsungTV|Switch)|Editor", RegexOptions.IgnoreCase)) return;
        lock (gate)
        {
            // It stays with the first, unless that one is gone. A Wii U can also have another address the next time.
            if (playerAddress is not null && !from.Equals(playerAddress) && (Connected || Environment.TickCount64 - heard < OtherAfterMs))
            {
                if (others.Add(from)) Put($"There is also a Wii U player at {from}. The one at {playerAddress} is used.");
                return;
            }
            var isNew = player is null || player["Port"] != port || !from.Equals(playerAddress);
            (player, playerAddress, heard) = (fields, from, Environment.TickCount64);
            if (!isNew) return;
        }
        Put($"Found the Wii U player at {from}, port {port}.");
        if (int.TryParse(fields.GetValueOrDefault("Flags"), out var flags) && (flags & 1) != 0)
            Put("This build has Autoconnect Profiler on, so the Editor connects straight to the Wii U, which doesn't work. Build it without.");
    }

    // ------------------------------------------------------------ passing on

    private void Accept()
    {
        while (!stop.IsCancellationRequested)
        {
            var editor = listener!.Accept();
            if (!Keep(editor)) return;
            Put("The Editor connected.");
            Background(() => Serve(editor));
        }
    }

    private bool Keep(Socket socket)
    {
        lock (gate)
        {
            if (!stop.IsCancellationRequested)
            {
                sockets.Add(socket);
                return true;
            }
        }
        socket.Dispose();
        return false;
    }

    private void Serve(Socket editor)
    {
        Socket? wiiu = null;
        try
        {
            wiiu = Connect(editor);
            if (wiiu is null || !Keep(wiiu)) return;
            editor.NoDelay = true;      // not on the Wii U's side: many small packets are too much for its network
            Interlocked.Increment(ref connected);
            Put($"Connected to the Wii U at {wiiu.RemoteEndPoint}.");
            try
            {
                using var ended = new CancellationTokenSource();
                var back = new Thread(() => Copy(editor, wiiu, fromPlayer: false, gatherMs: 30, ended)) { IsBackground = true };
                back.Start();
                Copy(wiiu, editor, fromPlayer: true, gatherMs: 0, ended);
                back.Join();
            }
            finally
            {
                Interlocked.Decrement(ref connected);
                // The next connection is another recording.
                lock (gate) if (!Connected) CloseRecorder();
            }
            Put("Disconnected.");
        }
        finally
        {
            lock (gate)
            {
                sockets.Remove(editor);
                if (wiiu is not null) sockets.Remove(wiiu);
            }
            editor.Dispose();
            wiiu?.Dispose();
        }
    }

    /// <summary>The connection to the player, or null when there is none.</summary>
    private Socket? Connect(Socket editor)
    {
        bool Gone() => stop.IsCancellationRequested || editor.Poll(0, SelectMode.SelectRead) && editor.Available == 0;
        var clock = Stopwatch.StartNew();
        while (Player is null)
        {
            if (Gone()) { Put("The Editor left."); return null; }
            if (clock.Elapsed.TotalSeconds > 30)
            {
                Put("No Wii U player has announced itself. Is the title running, is it a Development Build, and is the Wii U on this network? The Windows firewall must also let this app through.");
                return null;
            }
            stop.Token.WaitHandle.WaitOne(200);
        }
        // It sometimes doesn't answer for a while, so the Editor is kept waiting.
        clock.Restart();
        while (true)
        {
            var to = Player!;
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                limit.CancelAfter(15000);
                socket.ConnectAsync(to, limit.Token).AsTask().GetAwaiter().GetResult();
                return socket;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                if (Gone()) { Put("The Editor left."); return null; }
                var why = e is SocketException ? e.Message : "no answer";
                if (clock.Elapsed.TotalSeconds > 90) { Put($"Gave up connecting to {to}: {why}"); return null; }
                Put($"Can't connect to {to} yet: {why}");
                stop.Token.WaitHandle.WaitOne(1000);
            }
        }
    }

    /// <summary>Copies one direction until either side ends.</summary>
    /// <param name="gatherMs">How long to collect before sending on. The Editor sends many tiny messages, which would flood the Wii U one by one.</param>
    /// <param name="ended">Canceled when one direction has ended, which ends the other.</param>
    private void Copy(Socket from, Socket to, bool fromPlayer, int gatherMs, CancellationTokenSource ended)
    {
        var buffer = new byte[1 << 18];
        var have = 0;
        bool Receive()
        {
            if (have == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
            // A shutdown here doesn't wake a Receive that already waits.
            while (!from.Poll(200_000, SelectMode.SelectRead))
                if (ended.IsCancellationRequested) return false;
            var got = from.Receive(buffer, have, buffer.Length - have, SocketFlags.None);
            have += got;
            if (fromPlayer) Interlocked.Add(ref bytes, got);
            return got > 0;
        }
        try
        {
            while (Receive())
            {
                var open = true;
                for (var clock = Stopwatch.StartNew(); open && gatherMs > 0 && clock.ElapsedMilliseconds < gatherMs;)
                {
                    if (!from.Poll((int)Math.Max(0, gatherMs - clock.ElapsedMilliseconds) * 1000, SelectMode.SelectRead)) break;
                    open = Receive();
                }

                // The whole messages are moved together at the start of the buffer, without the ones that are left out.
                var whole = 0;
                var kept = 0;
                var inFormat = true;
                var original = new List<(byte[] Message, ProfilerFrame? Frame)>();
                while (have - whole >= ProfilerMessage.HeadSize)
                {
                    var head = buffer.AsSpan(whole, ProfilerMessage.HeadSize);
                    var size = BinaryPrimitives.ReadUInt32LittleEndian(head[20..]);
                    if (BinaryPrimitives.ReadUInt32LittleEndian(head) != ProfilerMessage.Magic || size > ProfilerMessage.MostSize) { inFormat = false; break; }
                    var length = ProfilerMessage.HeadSize + (int)size;
                    if (have - whole < length) break;
                    var message = buffer.AsSpan(whole, length).ToArray();
                    var (frame, damaged) = fromPlayer ? ReadFrame(message) : (null, false);
                    original.Add((message, frame));
                    if (!damaged)
                    {
                        for (var word = 4; word < 20; word += 4) head.Slice(word, 4).Reverse();
                        Buffer.BlockCopy(buffer, whole, buffer, kept, length);
                        kept += length;
                    }
                    whole += length;
                }
                if (!inFormat)
                {
                    Put($"{(fromPlayer ? "The Wii U" : "The Editor")} sends something else now, which is passed on as it is.");
                    Buffer.BlockCopy(buffer, whole, buffer, kept, have - whole);
                    kept += have - whole;
                    whole = have;
                }
                var (sent, clock2) = (DateTime.Now, Stopwatch.StartNew());
                for (var done = 0; done < kept;) done += to.Send(buffer, done, kept - done, SocketFlags.None);
                var ms = clock2.Elapsed.TotalMilliseconds;
                Buffer.BlockCopy(buffer, whole, buffer, 0, have - whole);
                have -= whole;
                // After it was sent, so that it waits for nothing.
                foreach (var (message, frame) in original)
                {
                    if (fromPlayer) Look(message.AsSpan(4, 16), message.AsSpan(ProfilerMessage.HeadSize), frame);
                    Record(fromPlayer, sent, ms, message);
                }
                if (!inFormat)
                {
                    while (Receive())
                    {
                        for (var done = 0; done < have;) done += to.Send(buffer, done, have - done, SocketFlags.None);
                        have = 0;
                    }
                    return;
                }
                if (!open) return;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        finally
        {
            ended.Cancel();
            foreach (var socket in new[] { from, to })
                try { socket.Shutdown(SocketShutdown.Both); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// A frame in a message from the player, read. Now and then the Wii U sends one with a wrong number in it, such
    /// as a count that is really text. The Editor doesn't check its frames and crashes on such a one, so it is left out.
    /// </summary>
    private (ProfilerFrame? Frame, bool Damaged) ReadFrame(byte[] message)
    {
        if (!message.AsSpan(4, 16).SequenceEqual(ProfilerMessage.Frame)) return (null, false);
        try { return (ProfilerFrame.Parse(message.AsSpan(ProfilerMessage.HeadSize)), false); }
        catch (InvalidDataException e)
        {
            var count = Interlocked.Increment(ref badFrames);
            if (count <= 5) Put($"The Wii U sent a damaged frame ({e.Message}). It is left out, as it would crash the Editor.");
            else if (count == 6) Put("More damaged frames are left out without saying so.");
            return (null, true);
        }
    }

    private void Look(ReadOnlySpan<byte> id, ReadOnlySpan<byte> payload, ProfilerFrame? frame)
    {
        if (frame is not null)
        {
            Interlocked.Increment(ref frames);
            while (Newest.Count >= 600) Newest.TryDequeue(out _);
            Newest.Enqueue(frame);
        }
        else if (ProfilerMessage.IsLog(id))
        {
            Interlocked.Increment(ref logs);
            if (ProfilerMessage.LogText(payload) is { Length: > 0 } text) Put("Wii U: " + text.Split('\n')[0].Trim());
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (stop.IsCancellationRequested) return;
            stop.Cancel();
            CloseRecorder();
            timer?.Dispose();
            listener?.Dispose();
            announcements?.Dispose();
            foreach (var socket in sockets.ToArray()) socket.Dispose();
        }
    }
}

/// <summary>Saves the messages of a connection one file per stream, so a session can be analysed later.</summary>
internal sealed class ProfilerRecorder : IDisposable
{
    public const string FromPlayer = "w2p_in.bin", FromEditor = "e2p_in.bin";

    private readonly FileStream player;
    private readonly FileStream editor;
    private readonly StreamWriter index;
    private readonly DateTime start;

    /// <param name="start">When its first message was sent on, from which the others are timed.</param>
    public ProfilerRecorder(string folder, DateTime start)
    {
        this.start = start;
        var name = Path.Combine(folder, start.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture));
        Folder = name;
        for (var i = 2; Directory.Exists(Folder); i++) Folder = $"{name} ({i})";
        Directory.CreateDirectory(Folder);
        player = Open(FromPlayer);
        editor = Open(FromEditor);
        index = new StreamWriter(Open("messages.txt"), new UTF8Encoding(false)) { NewLine = "\n" };
        index.WriteLine("time_s  direction  guid  size  send_ms");
    }

    public string Folder { get; }
    public long Bytes { get; private set; }

    private FileStream Open(string name) => new(Path.Combine(Folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);

    public void Write(bool fromPlayer, DateTime sent, double sendMs, ReadOnlySpan<byte> message)
    {
        (fromPlayer ? player : editor).Write(message);
        Bytes += message.Length;
        index.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{(sent - start).TotalSeconds,9:0.000}  {(fromPlayer ? "w2p" : "e2p")}  {Convert.ToHexString(message[4..20]).ToLowerInvariant()}  {message.Length - ProfilerMessage.HeadSize}  {sendMs:0.0}"));
    }

    public void Flush()
    {
        player.Flush();
        editor.Flush();
        index.Flush();
    }

    public void Dispose()
    {
        // All three, also when one fails.
        try { player.Dispose(); }
        finally
        {
            try { editor.Dispose(); }
            finally { index.Dispose(); }
        }
    }
}
