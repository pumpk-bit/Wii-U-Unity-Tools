using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WiiUUnityTools;

/// <summary>
/// Edge (or Chrome) without a window, controlled over a pair of pipes. Its profile is a temporary one, it can't reach any
/// network, and it ends with the pipes, so also when this app does.
/// </summary>
internal sealed class Chromium : IDisposable
{
    private readonly Process process;
    private readonly AnonymousPipeServerStream toBrowser;
    private readonly AnonymousPipeServerStream fromBrowser;
    private readonly TempFolder profile;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> waiting = [];
    private readonly Lock writing = new();
    private int count;
    private string? session;
    private volatile bool closed;

    /// <summary>Something happened in the page; on a thread of its own.</summary>
    public event Action<string, JsonElement>? Event;

    public bool IsClosed => closed;

    private Chromium(Process process, AnonymousPipeServerStream toBrowser, AnonymousPipeServerStream fromBrowser, TempFolder profile)
    {
        this.process = process;
        this.toBrowser = toBrowser;
        this.fromBrowser = fromBrowser;
        this.profile = profile;
        new Thread(Read) { IsBackground = true, Name = "Preview" }.Start();
    }

    public static string? Find() => AppPaths.Browser;

    /// <exception cref="InvalidDataException">It can't be started; the message is for the user.</exception>
    public static async Task<Chromium> StartAsync()
    {
        if (AppPaths.Now.Browser is { Length: > 0 } chosen)
            return await StartAsync(Find() ?? throw new InvalidDataException($"The browser for the preview isn't there any more: {chosen}. Choose it again on the Settings page."));
        // Edge can stop starting without a window for a while, such as when it has updated itself while it runs: Chrome
        // is tried then, if it's there.
        var installed = AppPaths.InstalledBrowsers().ToArray();
        if (installed.Length == 0) throw new InvalidDataException("The preview needs Microsoft Edge or Google Chrome, and neither was found. Choose one on the Settings page.");
        for (var i = 0; ; i++)
        {
            try { return await StartAsync(installed[i]); }
            catch (InvalidDataException) when (i < installed.Length - 1) { }
        }
    }

    private static async Task<Chromium> StartAsync(string tool)
    {
        var profile = new TempFolder();
        var to = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable, 1 << 16);
        var from = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable, 1 << 20);
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[]
        {
            "--headless=new", "--remote-debugging-pipe", $"--remote-debugging-io-pipes={to.GetClientHandleAsString()},{from.GetClientHandleAsString()}",
            $"--user-data-dir={profile.Folder}", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync", "--disable-component-update",
            "--disable-background-networking", "--disable-client-side-phishing-detection", "--disable-breakpad", "--hide-scrollbars", "--autoplay-policy=no-user-gesture-required",
            // An http link stays one.
            "--disable-features=HttpsUpgrades,HttpsFirstBalancedMode,HttpsFirstBalancedModeAutoEnable,msEdgeAutomaticHttps",
            // Everything is answered by this app. What isn't goes nowhere.
            "--proxy-server=http://127.0.0.1:9", "--proxy-bypass-list=<-loopback>", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp", "about:blank",
        }) start.ArgumentList.Add(argument);
        Process process;
        try { process = Process.Start(start)!; }
        catch (Win32Exception e)
        {
            to.Dispose();
            from.Dispose();
            profile.Dispose();
            throw new InvalidDataException($"{Path.GetFileName(tool)} can't be started: {e.Message}", e);
        }
        to.DisposeLocalCopyOfClientHandle();
        from.DisposeLocalCopyOfClientHandle();
        var browser = new Chromium(process, to, from, profile);
        try
        {
            var made = await browser.AskAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }).WaitAsync(TimeSpan.FromSeconds(20));
            var attached = await browser.AskAsync("Target.attachToTarget", new JsonObject { ["targetId"] = made.GetProperty("targetId").GetString(), ["flatten"] = true });
            browser.session = attached.GetProperty("sessionId").GetString();
            return browser;
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException or KeyNotFoundException)
        {
            browser.Dispose();
            throw new InvalidDataException($"{Path.GetFileName(tool)} doesn't answer, so there is no preview.", e);
        }
    }

    /// <exception cref="IOException">The browser is gone.</exception>
    /// <exception cref="InvalidOperationException">It refused.</exception>
    public Task<JsonElement> AskAsync(string method, JsonObject? parameters = null)
    {
        var id = Interlocked.Increment(ref count);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = answer;
        if (!Write(id, method, parameters) && waiting.TryRemove(id, out _)) answer.TrySetException(new IOException("The preview's browser was closed."));
        return answer.Task;
    }

    /// <summary>Without waiting for the answer.</summary>
    public void Tell(string method, JsonObject? parameters = null) => Write(Interlocked.Increment(ref count), method, parameters);

    private bool Write(int id, string method, JsonObject? parameters)
    {
        if (closed) return false;
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? [] };
        if (session is not null) message["sessionId"] = session;
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\0");
        try
        {
            using var one = writing.EnterScope();
            toBrowser.Write(bytes);
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    private void Read()
    {
        var buffer = new byte[1 << 18];
        using var message = new MemoryStream();
        try
        {
            int got;
            while ((got = fromBrowser.Read(buffer)) > 0)
            {
                var rest = buffer.AsSpan(0, got);
                int end;
                while ((end = rest.IndexOf((byte)0)) >= 0)
                {
                    message.Write(rest[..end]);
                    Handle(message.ToArray());
                    message.SetLength(0);
                    rest = rest[(end + 1)..];
                }
                message.Write(rest);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        closed = true;
        foreach (var id in waiting.Keys)
            if (waiting.TryRemove(id, out var answer)) answer.TrySetException(new IOException("The preview's browser was closed."));
    }

    private void Handle(byte[] message)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(message).RootElement; }
        catch (JsonException) { return; }
        // A message without the expected fields is skipped: it must neither end the reading nor the app.
        try
        {
            if (root.TryGetProperty("id", out var id))
            {
                if (!id.TryGetInt32(out var number) || !waiting.TryRemove(number, out var answer)) return;
                if (root.TryGetProperty("error", out var error)) answer.TrySetException(new InvalidOperationException(error.ToString()));
                else answer.TrySetResult(root.TryGetProperty("result", out var result) ? result : default);
            }
            else if (root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String)
                Event?.Invoke(method.GetString()!, root.TryGetProperty("params", out var p) ? p : default);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            System.Diagnostics.Debug.WriteLine($"Chromium: skipped a message: {e.Message}");
        }
    }

    public void Dispose()
    {
        closed = true;
        try { toBrowser.Dispose(); }
        catch (IOException) { }
        // It ends by itself when its pipe does; this is for when it doesn't. The profile can only be deleted afterwards,
        // also when the app is being closed.
        new Thread(() =>
        {
            try
            {
                if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
            process.Dispose();
            fromBrowser.Dispose();
            for (var i = 0; i < 10 && Directory.Exists(profile.Folder); i++)
            {
                profile.Dispose();
                if (Directory.Exists(profile.Folder)) Thread.Sleep(300);
            }
        }).Start();
    }
}
