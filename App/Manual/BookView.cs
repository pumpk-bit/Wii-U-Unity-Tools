using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>
/// The pages of an XHTML manual with their scripts, effects and animations, in a browser without a window.
/// It gets a made-up address: every file it asks for comes from the book's folder. From elsewhere it can only have pictures,
/// sounds, videos and the like, and only when <see cref="Internet"/> is on.
/// The mouse is a finger, as on the GamePad: tap, and drag to scroll (the wheel does too).
/// </summary>
internal sealed partial class BookView : Control
{
    private const string Host = "http://manual.invalid/";
    private const string Agent = "Mozilla/5.0 (Nintendo WiiU) AppleWebKit/536.30 (KHTML, like Gecko) NX/3.0.4.2.12 NintendoBrowser/4.3.2.11274.US";

    // A PC has no font with the console's button symbols: they become pictures or small signs in the preview.
    private static readonly string Symbols = $$"""
        (() => {
            const signs = {{new JsonObject(ManualButtons.All.Select(s => KeyValuePair.Create<string, JsonNode?>(s.Glyph.ToString(), s.Icon is { } icon
                ? new JsonArray([.. icon.Shapes.Select(shape => new JsonArray(shape.Path, shape.Color is { } color ? ManualProject.ToHtml(color) : "currentColor"))])
                : s.Shown))).ToJsonString()}};
            function picture(shapes) {
                const svg = 'http://www.w3.org/2000/svg', all = document.createElementNS(svg, 'svg');
                all.setAttribute('viewBox', '{{ButtonIcon.From}} {{ButtonIcon.From}} {{ButtonIcon.Size}} {{ButtonIcon.Size}}');
                all.setAttribute('style', 'display:inline-block;position:static;width:1.1em;height:1.1em;margin:0;vertical-align:-0.2em;');
                for (const [d, fill] of shapes) {
                    const one = document.createElementNS(svg, 'path');
                    one.setAttribute('d', d);
                    one.setAttribute('style', 'fill:' + fill + ';stroke:none');
                    all.append(one);
                }
                return all;
            }
            const any = new RegExp('[' + Object.keys(signs).join('') + ']');
            function change(node) {
                if (node.nodeType === 1 && !/^(script|style|textarea|title|option|svg|text)$/i.test(node.localName)) for (const child of [...node.childNodes]) change(child);
                if (node.nodeType !== 3 || !any.test(node.data) || !node.parentNode) return;
                const parts = document.createDocumentFragment();
                for (const c of node.data) {
                    if (!signs[c]) { parts.append(c); continue; }
                    if (typeof signs[c] !== 'string') { parts.append(picture(signs[c])); continue; }
                    const sign = document.createElementNS('http://www.w3.org/1999/xhtml', 'span');
                    sign.textContent = signs[c];
                    sign.setAttribute('style', 'display:inline-block;min-width:0.9em;padding:0 0.15em;border:0.08em solid currentColor;border-radius:0.8em;font-size:0.8em;line-height:1.15;text-align:center;');
                    parts.append(sign);
                }
                node.replaceWith(parts);
            }
            document.addEventListener('DOMContentLoaded', () => {
                if (!document.body) return;
                change(document.body);
                new MutationObserver(all => { for (const one of all) for (const node of one.addedNodes) change(node); }).observe(document.body, { childList: true, subtree: true });
            });
        })();
        """;

    // Animations that count frames were made for the console's 60 in a second; a PC's screen may have more.
    private const string Frames = """
        (() => {
            const real = window.requestAnimationFrame.bind(window);
            let waiting = new Map(), count = 0, last = -1000, asked = false;
            function tick(time) {
                asked = false;
                const gone = time - last;
                if (gone >= 1000 / 60 - 1) {
                    last = gone > 100 ? time : time - gone % (1000 / 60);
                    if (time - last > 1000 / 60 - 1) last = time;
                    const now = waiting;
                    waiting = new Map();
                    for (const [, f] of now) try { f(time); } catch (e) { setTimeout(() => { throw e; }); }
                }
                if (waiting.size) ask();
            }
            function ask() { if (!asked) { asked = true; real(tick); } }
            function request(f) { waiting.set(++count, f); ask(); return count; }
            function cancel(id) { waiting.delete(id); }
            window.requestAnimationFrame = window.webkitRequestAnimationFrame = request;
            window.cancelAnimationFrame = window.webkitCancelAnimationFrame = window.webkitCancelRequestAnimationFrame = cancel;
        })();
        """;

    // The browser's own full screen forgets the size the preview gives it, and the page comes cut off: an element that
    // asks for it, as the videos of Nintendo's manuals do, is laid over the whole page instead. It takes every tap, and the
    // console leaves it with a button the PC hasn't: the preview is told, so that it can say how to leave it.
    private const string FullBinding = "wiiuPreviewFull";
    private const string FullScreen = $$"""
        (() => {
            let whole = null, before = null;
            function tell() { try { window.{{FullBinding}}(whole || document.querySelector('.whole-screen') ? '1' : ''); } catch (e) { } }
            function leave() {
                if (!whole) return;
                const was = whole;
                whole = null;
                if (before === null) was.removeAttribute('style');
                else was.setAttribute('style', before);
            }
            function enter() {
                leave();
                whole = this;
                before = this.getAttribute('style');
                this.setAttribute('style', (before || '') + ';position:fixed!important;left:0!important;top:0!important;right:auto!important;bottom:auto!important;width:100vw!important;height:100vh!important;max-width:none!important;max-height:none!important;margin:0!important;z-index:2147483647!important;background:#000!important;object-fit:contain!important;transform:none!important;');
                tell();
                return Promise.resolve();
            }
            for (const name of ['requestFullscreen', 'webkitRequestFullscreen', 'webkitRequestFullScreen']) Element.prototype[name] = enter;
            window.wiiuPreviewLeave = () => { leave(); tell(); };
            // A video that ends may be taken out of the page.
            setInterval(() => { if (whole && !whole.isConnected) { whole = null; tell(); } }, 300);
            document.addEventListener('click', () => setTimeout(tell, 0), true);
        })();
        """;

    private const string LeaveFullScreen = $"window.wiiuPreviewLeave && window.wiiuPreviewLeave(); document.querySelectorAll('.whole-screen').forEach(b => b.classList.remove('whole-screen')); try {{ window.{FullBinding}(''); }} catch (e) {{ }} 0";

    // What a media player asks for is answered in parts.
    private const int MostPart = 1 << 20;

    private readonly System.Windows.Forms.Timer sizing = new() { Interval = 150 };
    // Pages that were asked for, so that they aren't taken for followed links.
    private readonly List<string> asked = [];
    private Chromium? browser;
    private Task<Chromium?>? starting;
    private Bitmap? picture;
    private string message = "";
    private bool warning;
    private string shown = "";
    private volatile string folder = "";
    private volatile IReadOnlyDictionary<string, string> types = new Dictionary<string, string>();
    private readonly ConcurrentDictionary<string, Lazy<Task<Web.Got?>>> outside = [];
    private bool touching, casting, disposed, loaded, full;
    private volatile bool internet;
    private string language = "USA_en";
    private string? environment;
    private Task pretending = Task.CompletedTask;
    private int turn;
    private long fitted;
    private string? main;
    private Size view = new(Epub.PageWidth, Epub.PageHeight);

    public BookView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = MainForm.Canvas;
        Font = new Font("Segoe UI", 9.5f);
        AccessibleName = "Preview";
        sizing.Tick += (_, _) => { sizing.Stop(); Fit(); };
    }

    /// <summary>A link in a page led to another one.</summary>
    public event Action<string>? Followed;

    /// <summary>A link led to a website, which the console opens outside the manual.</summary>
    public event Action<string>? Outside;

    /// <summary>A script has a problem: the file, and what it is.</summary>
    public event Action<string>? Failed;

    /// <summary>Whether the console is online. The page is loaded again.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Internet
    {
        get => internet;
        set
        {
            if (internet == value) return;
            internet = value;
            outside.Clear();
            if (browser is { IsClosed: false } open) Ui.Fire(AgainAsync(open), this);
        }
    }

    private async Task AgainAsync(Chromium open)
    {
        var now = ++turn;
        await (pretending = PretendAsync(open, pretending));
        // Another page may have been asked for meanwhile.
        if (!loaded || now != turn || browser != open) return;
        asked.Add(shown);
        open.Tell("Page.reload", new JsonObject { ["ignoreCache"] = true });
    }

    /// <summary>The page that is shown, as a file.</summary>
    public string? File => shown == "" ? null : Path.Combine(folder, shown.Replace('/', '\\'));

    /// <summary>The page that is shown, if it's of this book.</summary>
    public string? PageOf(string book) => folder == book && shown != "" ? shown : null;

    /// <param name="media">The types the book's package gives its files.</param>
    /// <param name="code">The region and language the console has, such as EUR_en.</param>
    public async Task ShowAsync(string book, string page, IReadOnlyDictionary<string, string> media, string code)
    {
        var now = ++turn;
        var again = loaded && shown == page;
        (folder, types, shown) = (book, media, page);
        var other = language != code;
        language = code;
        if (browser is null or { IsClosed: true })
        {
            // It may have been closed from outside.
            if (browser is not null) Forget();
            Say("Starting the preview…", false);
            var made = await (starting ??= StartAsync());
            if (made is null || disposed || now != turn) return;
            again = false;
        }
        else
        {
            if (other) pretending = PretendAsync(browser, pretending);
            await pretending;
            if (disposed || now != turn || browser is null) return;
        }
        loaded = true;
        Say("", false);
        // A reload keeps the place the page is scrolled to.
        if (again) browser!.Tell("Page.reload", new JsonObject { ["ignoreCache"] = true });
        else
        {
            asked.Add(page);
            browser!.Tell("Page.navigate", new JsonObject { ["url"] = Host + Epub.Link(page) });
        }
    }

    public void ShowText(string text)
    {
        turn++;
        shown = "";
        loaded = false;
        Quiet();
        Say(text, true);
    }

    private void Say(string text, bool warn)
    {
        if (message == text) return;
        (message, warning) = (text, warn);
        Invalidate();
    }

    // ------------------------------------------------------------ the browser

    private async Task<Chromium?> StartAsync()
    {
        try
        {
            var made = await Chromium.StartAsync();
            made.Event += (method, data) => Happened(made, method, data);
            try
            {
                // Before anything can be asked for.
                await made.AskAsync("Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*" }) });
                await made.AskAsync("Page.enable");
                await made.AskAsync("Network.enable");
                await made.AskAsync("Network.setCacheDisabled", new JsonObject { ["cacheDisabled"] = true });
                await made.AskAsync("Emulation.setUserAgentOverride", new JsonObject { ["userAgent"] = Agent });
                await made.AskAsync("Emulation.setTouchEmulationEnabled", new JsonObject { ["enabled"] = true, ["maxTouchPoints"] = 1 });
                // The console has one font, without serifs.
                await made.AskAsync("Page.setFontFamilies", new JsonObject { ["fontFamilies"] = new JsonObject { ["standard"] = "Segoe UI", ["serif"] = "Segoe UI", ["sansSerif"] = "Segoe UI" } });
                await made.AskAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = Symbols });
                await made.AskAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = Frames });
                await made.AskAsync("Runtime.enable");
                await made.AskAsync("Runtime.addBinding", new JsonObject { ["name"] = FullBinding });
                await made.AskAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = FullScreen });
                environment = null;
                await (pretending = PretendAsync(made, Task.CompletedTask));
            }
            catch
            {
                made.Dispose();
                throw;
            }
            if (disposed)
            {
                made.Dispose();
                return null;
            }
            browser = made;
            Fit();
            return made;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException)
        {
            starting = null;
            if (!disposed) Say(e.Message, true);
            return null;
        }
    }

    /// <summary>What the console's viewer has for scripts: its region and language, and whether it's online.</summary>
    private async Task PretendAsync(Chromium on, Task before)
    {
        await before;
        try { await PretendAsync(on); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    private async Task PretendAsync(Chromium on)
    {
        if (environment is { } old)
        {
            environment = null;
            await on.AskAsync("Page.removeScriptToEvaluateOnNewDocument", new JsonObject { ["identifier"] = old });
        }
        var viewer = new JsonObject { ["platform"] = "WUP", ["region"] = language[..3], ["language"] = Epub.Language(language) };
        var made = await on.AskAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject
        {
            ["source"] = $$"""
                (() => {
                    const viewer = {{viewer.ToJsonString()}};
                    viewer.notifyPlayReport = function () { };
                    window.wiiuEpub = viewer;
                    Object.defineProperty(Navigator.prototype, 'onLine', { get: () => {{(internet ? "true" : "false")}}, configurable: true });
                })();
                """,
        });
        environment = made.GetProperty("identifier").GetString();
    }

    // Nothing goes on playing where it isn't seen.
    private void Quiet() => browser?.Tell("Runtime.evaluate", new JsonObject { ["expression"] = "document.querySelectorAll('video,audio').forEach(m => m.pause())" });

    private void Forget()
    {
        browser?.Dispose();
        (browser, starting, casting, loaded) = (null, null, false, false);
        asked.Clear();
    }

    private float Scaling => Math.Max(0.05f, Math.Min(Width / (float)Epub.PageWidth, Height / (float)Epub.PageHeight));
    private float Left0 => (Width - Epub.PageWidth * Scaling) / 2;

    // As wide as the GamePad's screen, and as high as there is room.
    private void Fit()
    {
        if (browser is null || Width < 20 || Height < 20) return;
        fitted = Environment.TickCount64;
        view = new Size(Epub.PageWidth, Math.Max(Epub.PageHeight, (int)(Height / Scaling)));
        browser.Tell("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = view.Width, ["height"] = view.Height, ["deviceScaleFactor"] = 1, ["mobile"] = false });
        if (casting) browser.Tell("Page.stopScreencast");
        casting = Visible;
        if (casting) browser.Tell("Page.startScreencast", new JsonObject { ["format"] = "jpeg", ["quality"] = 88, ["maxWidth"] = view.Width, ["maxHeight"] = view.Height });
    }

    private void Happened(Chromium from, string method, JsonElement data)
    {
        switch (method)
        {
            case "Fetch.requestPaused":
                Answer(from, data);
                break;
            case "Page.screencastFrame":
                from.Tell("Page.screencastFrameAck", new JsonObject { ["sessionId"] = data.GetProperty("sessionId").GetInt32() });
                Frame(data);
                break;
            case "Page.loadEventFired":
                // A page that doesn't move may not be cast.
                Background(CaptureAsync(from));
                break;
            case "Runtime.exceptionThrown":
                if (Problem(data) is { } problem) Later(() => Failed?.Invoke(problem));
                break;
            case "Runtime.bindingCalled":
                if (data.GetProperty("name").GetString() != FullBinding) return;
                var whole = data.GetProperty("payload").GetString() == "1";
                Later(() =>
                {
                    if (full == whole) return;
                    full = whole;
                    Invalidate();
                    // Going in and out of full screen forgets the page's size, and the pictures come small.
                    sizing.Stop();
                    sizing.Start();
                });
                break;
            case "Page.javascriptDialogOpening":
                from.Tell("Page.handleJavaScriptDialog", new JsonObject { ["accept"] = true });
                break;
            case "Page.frameNavigated":
                var page = data.GetProperty("frame");
                if (!page.TryGetProperty("parentId", out _))
                {
                    main = page.GetProperty("id").GetString();
                    Later(() =>
                    {
                        if (!full) return;
                        full = false;
                        Invalidate();
                    });
                }
                if (page.TryGetProperty("parentId", out _) || page.GetProperty("url").GetString() is not { } url || !url.StartsWith(Host, StringComparison.Ordinal)) return;
                var path = Uri.UnescapeDataString(url[Host.Length..].Split('?', '#')[0]);
                Later(() => Went(path));
                break;
        }
    }

    private static string? Problem(JsonElement data)
    {
        if (!data.TryGetProperty("exceptionDetails", out var details)) return null;
        var said = details.TryGetProperty("exception", out var thrown) && thrown.TryGetProperty("description", out var description) ? description.GetString() : details.TryGetProperty("text", out var text) ? text.GetString() : null;
        if (said is null) return null;
        var place = details.TryGetProperty("url", out var url) && url.GetString() is { } u && u.StartsWith(Host, StringComparison.Ordinal) ? Uri.UnescapeDataString(u[Host.Length..].Split('?', '#')[0]).Split('/')[^1] : "";
        var line = details.TryGetProperty("lineNumber", out var number) ? number.GetInt32() + 1 : 0;
        return $"{(place == "" ? "Script" : $"{place}, line {line}")}: {said.Split('\n')[0]}";
    }

    private void Frame(JsonElement data)
    {
        Bitmap frame;
        try
        {
            using var read = new Bitmap(new MemoryStream(data.GetProperty("data").GetBytesFromBase64()));
            frame = new Bitmap(read);
        }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or FormatException) { return; }
        Later(() =>
        {
            picture?.Dispose();
            picture = frame;
            Invalidate();
            // The browser forgets the size it was given now and then, such as when a video starts or ends, and its
            // pictures come small: it's given it again, as when the window is resized. Not again and again, though.
            if ((frame.Width < view.Width * 0.95 || frame.Height < view.Height * 0.95) && Environment.TickCount64 - fitted > 1000)
            {
                sizing.Stop();
                sizing.Start();
            }
        }, frame.Dispose);
    }

    private async Task CaptureAsync(Chromium from)
    {
        try { Frame(await from.AskAsync("Page.captureScreenshot", new JsonObject { ["format"] = "jpeg", ["quality"] = 88 })); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    private void Went(string page)
    {
        if (page == shown) asked.Clear();
        else if (!asked.Remove(page) && shown != "")
        {
            shown = page;
            Followed?.Invoke(page);
        }
    }

    /// <summary>
    /// Work started on the browser's own thread, where the control may not be touched: a problem that isn't expected is
    /// told like a script's instead of being lost.
    /// </summary>
    private void Background(Task work) =>
        work.ContinueWith(done => Later(() => Failed?.Invoke(done.Exception!.GetBaseException().Message)), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private void Later(Action action, Action? otherwise = null)
    {
        try
        {
            if (!disposed && IsHandleCreated)
            {
                BeginInvoke(() =>
                {
                    if (disposed) otherwise?.Invoke();
                    else action();
                });
                return;
            }
        }
        catch (InvalidOperationException) { }
        otherwise?.Invoke();
    }

    /// <summary>A file of the book, with exactly this name: the console cares about case too.</summary>
    private void Answer(Chromium from, JsonElement request)
    {
        var id = request.GetProperty("requestId").GetString();
        var url = request.GetProperty("request").GetProperty("url").GetString() ?? "";
        var kind = request.TryGetProperty("resourceType", out var resource) ? resource.GetString() : "";
        var range = Asked(request.GetProperty("request"));
        if (!url.StartsWith(Host, StringComparison.Ordinal))
        {
            if (internet && (kind is "Image" or "Media" or "Stylesheet" or "Font" or "Script") && request.GetProperty("request").GetProperty("method").GetString() == "GET") Background(OutsideAsync(from, id, url, range));
            // A page stays where it is then.
            else
            {
                from.Tell("Fetch.failRequest", new JsonObject { ["requestId"] = id, ["errorReason"] = "Aborted" });
                if (kind == "Document" && ManualText.IsAddress(url) && request.TryGetProperty("frameId", out var frame) && frame.GetString() == main) Later(() => Outside?.Invoke(url));
            }
            return;
        }
        byte[]? body = null;
        var type = "text/plain";
        try
        {
            var path = Uri.UnescapeDataString(url[Host.Length..].Split('?', '#')[0]);
            var file = ManualProject.Inside(folder, path);
            var name = Path.GetFileName(file);
            if (System.IO.File.Exists(file) && Directory.EnumerateFiles(Path.GetDirectoryName(file)!, name).Any(f => Path.GetFileName(f) == name))
            {
                type = types.TryGetValue(path, out var told) ? told : Epub.TypeOf(path);
                // A picture, video or sound that is looked at itself.
                var alone = kind == "Document" ? type.Split('/')[0] switch { "image" => "img alt=\"\"", "video" => "video controls", "audio" => "audio controls", _ => "" } : "";
                if (alone != "")
                    (type, body) = ("text/html", System.Text.Encoding.UTF8.GetBytes($"<!DOCTYPE html><meta charset=\"utf-8\"><title>{name[(name.LastIndexOf('.') + 1)..]}</title><body style=\"margin:0;height:100vh;background:{(alone[0] == 'i' ? "#fff" : "#222")}\"><{alone} style=\"width:100%;height:100%;object-fit:contain\" src=\"{Uri.EscapeDataString(name)}\">"));
                else if (range is not null)
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    Part(from, id, type, stream.Length, range.Value, (start, length) =>
                    {
                        var part = new byte[length];
                        stream.Position = start;
                        stream.ReadExactly(part);
                        return part;
                    });
                    return;
                }
                else
                {
                    body = System.IO.File.ReadAllBytes(file);
                    if (type.Contains("javascript", StringComparison.Ordinal)) body = OldScript(body);
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { }
        Give(from, id, body is null ? 404 : 200, type, body ?? []);
    }

    /// <summary>The bytes that are asked for: from and, if it's told, to.</summary>
    private static (long From, long? To)? Asked(JsonElement request)
    {
        if (!request.TryGetProperty("headers", out var headers)) return null;
        foreach (var header in headers.EnumerateObject())
            if (header.Name.Equals("Range", StringComparison.OrdinalIgnoreCase) && RangeHeader().Match(header.Value.GetString() ?? "") is { Success: true } match && long.TryParse(match.Groups[1].Value, out var start))
                return (start, long.TryParse(match.Groups[2].Value, out var end) ? end : null);
        return null;
    }

    private static void Part(Chromium from, string? id, string type, long size, (long From, long? To) range, Func<long, int, byte[]> read)
    {
        if (range.From >= size || range.To < range.From)
        {
            Give(from, id, 416, type, [], Header("Content-Range", $"bytes */{size}"));
            return;
        }
        var length = (int)Math.Min(MostPart, Math.Min(range.To ?? size - 1, size - 1) - range.From + 1);
        Give(from, id, 206, type, read(range.From, length), Header("Content-Range", $"bytes {range.From}-{range.From + length - 1}/{size}"));
    }

    private static void Give(Chromium from, string? id, int code, string type, byte[] body, params JsonObject[] more)
    {
        var headers = new JsonArray(Header("Content-Type", type), Header("Cache-Control", "no-store"), Header("Accept-Ranges", "bytes"));
        foreach (var header in more) headers.Add((JsonNode)header);
        from.Tell("Fetch.fulfillRequest", new JsonObject { ["requestId"] = id, ["responseCode"] = code, ["responseHeaders"] = headers, ["body"] = Convert.ToBase64String(body) });
    }

    private async Task OutsideAsync(Chromium from, string? id, string url, (long From, long? To)? range)
    {
        var got = await outside.GetOrAdd(url, u => new(() => Web.GetAsync(u, Agent))).Value.ConfigureAwait(false);
        if (got is null) from.Tell("Fetch.failRequest", new JsonObject { ["requestId"] = id, ["errorReason"] = "Failed" });
        else if (range is { } r) Part(from, id, got.Type, got.Data.Length, r, (start, length) => got.Data.AsSpan((int)start, length).ToArray());
        else Give(from, id, 200, got.Type, got.Data);
    }

    /// <summary>
    /// The console's browser takes numbers such as 0123 in strict scripts, where today's ones refuse the whole script
    /// (the credits of Super Mario Maker): such a script isn't strict in the preview.
    /// </summary>
    internal static byte[] OldScript(byte[] script)
    {
        var text = System.Text.Encoding.Latin1.GetString(script);
        if (!Strict().IsMatch(text) || !OldNumber().IsMatch(text)) return script;
        // Every byte stays at its place.
        return System.Text.Encoding.Latin1.GetBytes(Strict().Replace(text, m => new string(' ', m.Length)));
    }

    [GeneratedRegex("""(["'])use strict\1""")]
    private static partial Regex Strict();

    [GeneratedRegex("""(?<![\w.$#"'\\-])0[0-9]+(?![\w.])""")]
    private static partial Regex OldNumber();

    [GeneratedRegex(@"^\s*bytes\s*=\s*(\d+)\s*-\s*(\d*)\s*$")]
    private static partial Regex RangeHeader();

    private static JsonObject Header(string name, string value) => new() { ["name"] = name, ["value"] = value };

    // ------------------------------------------------------------ the control

    protected override void OnPaint(PaintEventArgs e)
    {
        if (message != "" || picture is null)
        {
            TextRenderer.DrawText(e.Graphics, message, Font, Rectangle.Inflate(ClientRectangle, -14, -14), warning ? Ui.Warning : MainForm.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | (warning ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter));
            return;
        }
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(picture, new RectangleF(Left0, 0, picture.Width * Scaling, picture.Height * Scaling));
        if (!full) return;
        var hint = new Rectangle(0, Height - 30, Width, 30);
        using (var shade = new SolidBrush(Color.FromArgb(190, 0, 0, 0))) e.Graphics.FillRectangle(shade, hint);
        TextRenderer.DrawText(e.Graphics, "Full screen: Esc leaves it, F5 loads the page again", Font, hint, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    // Esc and F5 are the preview's, not the window's.
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Escape or Keys.F5 || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (browser is not { IsClosed: false } open || message != "" || e.Modifiers != Keys.None) return;
        if (e.KeyCode == Keys.Escape)
        {
            open.Tell("Runtime.evaluate", new JsonObject { ["expression"] = LeaveFullScreen });
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.F5 && loaded && shown != "")
        {
            // Whatever a page's script has got stuck in.
            asked.Add(shown);
            open.Tell("Page.reload", new JsonObject { ["ignoreCache"] = true });
            e.Handled = true;
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        sizing.Stop();
        sizing.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (browser is not null && Visible != casting) Fit();
        if (!Visible) Quiet();
    }

    private JsonObject At(Point at) => new() { ["x"] = Math.Round((at.X - Left0) / Scaling), ["y"] = Math.Round(at.Y / Scaling) };

    private void Touch(string type, Point? at) => browser?.Tell("Input.dispatchTouchEvent", new JsonObject { ["type"] = type, ["touchPoints"] = at is { } p ? new JsonArray(At(p)) : [] });

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || message != "" || touching) return;
        touching = true;
        Touch("touchStart", e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (touching) Touch("touchMove", e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !touching) return;
        touching = false;
        Touch("touchEnd", null);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (message != "" || browser is null) return;
        var wheel = At(e.Location);
        (wheel["type"], wheel["deltaX"], wheel["deltaY"]) = ("mouseWheel", 0, -e.Delta);
        browser.Tell("Input.dispatchMouseEvent", wheel);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            sizing.Dispose();
            browser?.Dispose();
            picture?.Dispose();
            picture = null;
        }
        var font = disposing ? Font : null;
        base.Dispose(disposing);
        // Its own, which a control doesn't dispose.
        font?.Dispose();
    }
}
