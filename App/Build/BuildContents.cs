using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

internal enum ItemState { Ok, Warning, Missing }

/// <summary>One thing a build has or lacks, for the Overview's list.</summary>
internal sealed record BuildItem(string Name, string File, ItemState State, string Detail);

/// <summary>What is in a build's meta folder, with the pictures to show.</summary>
internal sealed class BuildContents : IDisposable
{
    private BuildContents() { }

    public List<BuildItem> Items { get; } = [];
    public Bitmap? Icon { get; private set; }
    public Bitmap? TvImage { get; private set; }
    public Bitmap? GamePadImage { get; private set; }

    /// <summary>Reads the files; a broken or missing one becomes an item that says so.</summary>
    public static BuildContents Read(string buildFolder)
    {
        var contents = new BuildContents();
        string Meta(string file) => Path.Combine(buildFolder, "meta", file);

        contents.Icon = contents.AddImage("Icon", Meta("iconTex.tga"), 128, 128, 32);
        contents.TvImage = contents.AddImage("TV boot image", Meta("bootTvTex.tga"), 1280, 720, 24);
        contents.GamePadImage = contents.AddImage("GamePad boot image", Meta("bootDrcTex.tga"), 854, 480, 24);
        contents.AddLogo(Meta("bootLogoTex.tga"));
        contents.AddBootSound(Meta("bootSound.btsnd"));
        contents.AddMovie(Meta("bootMovie.h264"));
        contents.AddFile("Manual", Meta("Manual.bfma"), "SARC");
        // Unity puts the SDK's own in every build. The boot movie and logo are left alone.
        for (var i = 0; i < contents.Items.Count; i++)
            if (contents.Items[i] is { State: ItemState.Ok } item && DefaultMeta.Files.Contains(item.File) && DefaultMeta.IsDefault(Meta(item.File)))
                contents.Items[i] = item with { State = ItemState.Warning, Detail = $"The SDK's default, which Unity puts in every build · {item.Detail}" };
        return contents;
    }

    /// <summary>The bytes and files in code, content and meta, and how much of it is for debugging.</summary>
    public static (long Bytes, int Files, long DebugBytes) Measure(string buildFolder, CancellationToken cancel)
    {
        string[] debug = [".elf", ".map", ".dla", ".dlf", ".dnm", ".mdb", ".pdb"];
        long bytes = 0, debugBytes = 0;
        var files = 0;
        foreach (var part in new[] { "code", "content", "meta" })
        {
            var folder = new DirectoryInfo(Path.Combine(buildFolder, part));
            if (!folder.Exists) continue;
            foreach (var file in folder.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                cancel.ThrowIfCancellationRequested();
                bytes += file.Length;
                files++;
                if (debug.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)) debugBytes += file.Length;
            }
        }
        return (bytes, files, debugBytes);
    }

    private Bitmap? AddImage(string name, string path, int width, int height, int depth)
    {
        if (Bytes(name, path) is not { } data) return null;
        try
        {
            var (image, bits) = Tga.Read(data);
            var found = $"{image.Width}×{image.Height}, {bits}-bit";
            var right = image.Width == width && image.Height == height && bits == depth;
            Items.Add(new(name, Path.GetFileName(path), right ? ItemState.Ok : ItemState.Warning,
                right ? found : $"{found}; should be {width}×{height}, {depth}-bit"));
            return image;
        }
        catch (InvalidDataException e)
        {
            Items.Add(new(name, Path.GetFileName(path), ItemState.Warning, e.Message));
            return null;
        }
    }

    // What the Wii U Menu takes is narrower than what the SDK checks: see BootMovie.
    private void AddLogo(string path)
    {
        if (Bytes("Boot logo", path) is not { } data) return;
        try
        {
            var (image, bits) = Tga.Read(data);
            using (image)
            {
                var found = $"{image.Width}×{image.Height}, {bits}-bit";
                var problem = BootMovie.LogoProblem(data, image.Width, image.Height);
                Items.Add(new("Boot logo", Path.GetFileName(path), problem is null ? ItemState.Ok : ItemState.Warning, problem is null ? found : $"{found}; {problem}"));
            }
        }
        catch (InvalidDataException e) { Items.Add(new("Boot logo", Path.GetFileName(path), ItemState.Warning, e.Message)); }
    }

    private void AddMovie(string path)
    {
        var file = Path.GetFileName(path);
        if (!File.Exists(path))
        {
            Items.Add(new("Boot movie", file, ItemState.Missing, ""));
            return;
        }
        try
        {
            var movie = BootMovie.Read(path, CancellationToken.None);
            var problem = movie.Problem ?? movie.Note;
            Items.Add(new("Boot movie", file, problem is null ? ItemState.Ok : ItemState.Warning, problem is null ? movie.Describe() : $"{movie.Describe()}; {problem}"));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Without ffprobe, at least the size.
            long size;
            try { size = new FileInfo(path).Length; }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException) { size = -1; }
            var big = size > BootMovie.MostBytes;
            Items.Add(new("Boot movie", file, big || e.Message.StartsWith("Not ", StringComparison.Ordinal) ? ItemState.Warning : ItemState.Ok,
                big ? $"{size:N0} bytes; at most {BootMovie.MostBytes:N0} fit (error 157-9999)" : e.Message.StartsWith("Not ", StringComparison.Ordinal) ? e.Message : Ui.ShowSize(size)));
        }
    }

    // Two big-endian numbers (which screens play it, and the loop start in samples), then 16-bit stereo sound.
    private void AddBootSound(string path)
    {
        if (Bytes("Boot sound", path) is not { } data) return;
        var file = Path.GetFileName(path);
        // The same checks as the Boot Sound page, so both say the same about a file.
        Sound sound;
        try { sound = BootSound.Read(data); }
        catch (InvalidDataException e)
        {
            Items.Add(new("Boot sound", file, ItemState.Warning, e.Message.TrimEnd('.')));
            return;
        }
        var loop = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)); // as written: Read ignores a loop past the end
        var detail = $"{sound.Seconds:0.0} s" + (loop > 0 ? $", loops from {loop / (double)BootSound.Rate:0.0} s" : "");
        var problem = loop >= sound.Frames ? "the loop starts after the end"
            : sound.Frames > BootSound.MaxFrames ? $"longer than {BootSound.MaxSeconds} s" : null;
        Items.Add(new("Boot sound", file, problem is null ? ItemState.Ok : ItemState.Warning, problem is null ? detail : $"{detail}; {problem}"));
    }

    private void AddFile(string name, string path, string? magic)
    {
        var file = Path.GetFileName(path);
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length == 0) Items.Add(new(name, file, ItemState.Warning, "Empty file"));
            else if (magic is not null && !Starts(stream, magic)) Items.Add(new(name, file, ItemState.Warning, "Not a manual file"));
            else Items.Add(new(name, file, ItemState.Ok, Ui.ShowSize(stream.Length)));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { Items.Add(new(name, file, ItemState.Missing, "")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Items.Add(new(name, file, ItemState.Warning, "Can't be read")); }
    }

    private static bool Starts(Stream stream, string magic)
    {
        Span<byte> head = stackalloc byte[magic.Length];
        return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length
            && head.SequenceEqual(System.Text.Encoding.ASCII.GetBytes(magic));
    }

    private byte[]? Bytes(string name, string path)
    {
        var file = Path.GetFileName(path);
        try
        {
            // Nothing read whole here is ever near this size.
            if (new FileInfo(path).Length > 64 << 20) throw new IOException();
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { Items.Add(new(name, file, ItemState.Missing, "")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Items.Add(new(name, file, ItemState.Warning, "Can't be read")); }
        return null;
    }

    public void Dispose()
    {
        Icon?.Dispose();
        TvImage?.Dispose();
        GamePadImage?.Dispose();
    }
}
