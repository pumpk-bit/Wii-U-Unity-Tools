using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

internal enum ImageKind { Download, Update }

/// <summary>
/// Makes an installable image of a build with the Cafe SDK's makecfmaster, as Unity's createMaster.cmd does. For a
/// devkit (CAT-R, CAT-DEV) that is all; for a retail Wii U it is then packed again with CafeSDKDeluxe's tools.
/// </summary>
internal sealed class ImageJob(ImageKind kind, UnityBuild build, UnityBuild? released, TitleOptions options, bool retail = false, string? gameFolder = null)
{
    public const string NoBase = "Choose the base: the build that was released.";
    private const string WorkName = "make-image";
    private readonly StringBuilder log = new();

    /// <summary>A line worth showing. Comes from any thread.</summary>
    public event Action<string>? Line;
    /// <summary>What is happening now; the second text changes all the time. Comes from any thread.</summary>
    public event Action<string, string>? Doing;

    public string Name => kind == ImageKind.Download ? Stem(build) : build.Name + "-patch";
    public string Wumad => Path.Combine(build.Folder, Name + ".wumad");
    public string OutputFolder => Path.Combine(build.Folder, kind == ImageKind.Download ? "copyToSDCard" : "patchToSDCard");
    public string? BaseWumad => released is null ? null : Path.Combine(released.Folder, Stem(released) + ".wumad");
    public string LogFile => Path.Combine(build.Folder, "temp", "make-image.log");
    /// <summary>Where the retail image goes: next to the builds, as CafeSDKDeluxe puts it.</summary>
    public string RetailFolder => Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(build.Folder))!, RetailPacker.FolderName, kind == ImageKind.Download ? build.Name : build.Name + "-patch");

    private static string? SdkRoot => AppPaths.CafeSdk;
    private static string Tool(string root) => Path.Combine([root, .. AppPaths.Makecfmaster]);
    private static string Stem(UnityBuild b) => Path.GetFileNameWithoutExtension(b.Rpx ?? "");

    /// <summary>What stands in the way of making the image. Reads the disk.</summary>
    public List<string> Problems()
    {
        var problems = new List<string>();
        if (SdkRoot is not { } root) problems.Add(AppPaths.SdkMissing);
        else if (!File.Exists(Tool(root))) problems.Add($"The Cafe SDK's makecfmaster wasn't found: {Tool(root)}");
        else if (root.Contains(' ')) problems.Add($"The Cafe SDK's path has a space in it, which its tools can't handle: {root}");

        foreach (var b in released is null ? new[] { build } : [build, released])
        {
            var now = UnityBuild.Check(b.Folder);
            if (now is null) problems.Add($"{b.Name} is no longer a Wii U build.");
            else if (!now.Complete) problems.Add($"{b.Name} is incomplete: {string.Join(", ", now.Problems)}");
            if (b.Folder.Contains(' ')) problems.Add($"The path has a space in it, which the Cafe SDK can't handle: {b.Folder}");
        }
        if (retail)
        {
            if (AppPaths.Deluxe(gameFolder) is null) problems.Add(AppPaths.DeluxeMissing);
            if (AppPaths.CommonKey is null) problems.Add(AppPaths.KeyMissing);
            if (kind == ImageKind.Update && SdkRoot is { } sdk && !File.Exists(Path.Combine([sdk, .. RetailPacker.DevKey])))
                problems.Add($"The Cafe SDK has no {Path.Combine(RetailPacker.DevKey)}, which opens its images.");
        }
        if (kind == ImageKind.Update)
        {
            if (released is null) problems.Add(NoBase);
            else if (SameFolder(released.Folder, build.Folder)) problems.Add("The base and the new build are the same folder.");
        }
        if (problems.Count > 0) return problems;

        try
        {
            var xml = BuildXml.Read(build.Folder);
            if (released is not null)
            {
                var baseXml = BuildXml.Read(released.Folder);
                if (!baseXml.TitleId.StartsWith("00050000", StringComparison.Ordinal)) problems.Add($"The base isn't a game: its title ID is {baseXml.TitleId}, not 00050000…");
                // Files that are gone from an update are taken for deleted, and the game then can't find them.
                int here = Count(build), there = Count(released);
                if (here < there) problems.Add($"The new build has {here} content files and the base has {there}. An update is made from a full build, so copy the missing files back.");
                xml.MatchBase(baseXml);
                xml.Set(options);
                // Checked once the options are in, so that it also holds when the version isn't being changed.
                if (xml.TitleVersion <= baseXml.TitleVersion) problems.Add($"The title version must be higher than the base's ({baseXml.TitleVersion}).");
            }
            else xml.Set(options);
            // cnuspacker gives every package a game's ID.
            if (retail && kind == ImageKind.Download && !xml.TitleId.StartsWith("00050000", StringComparison.Ordinal))
                problems.Add($"Retail images can only be made of games (00050000…): CafeSDKDeluxe's cnuspacker would make {xml.TitleId} one.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { problems.Add(e.Message); }
        return problems;
    }

    /// <summary>What the user should know before starting.</summary>
    public List<string> Notes()
    {
        var notes = new List<string>();
        if (File.Exists(Wumad))
        {
            notes.Add($"Replaces {Path.GetFileName(Wumad)} of {File.GetLastWriteTime(Wumad):g}.");
            if (kind == ImageKind.Download) notes.Add("If that one has been released, keep a copy: updates are made against the released master.");
        }
        if (Directory.Exists(OutputFolder) && Directory.EnumerateDirectories(OutputFolder, Name + "_p*").Any())
            notes.Add($"Replaces the image in {Path.GetFileName(OutputFolder)}.");
        try
        {
            var xml = BuildXml.Read(build.Folder);
            if (kind == ImageKind.Download && TitleId.IsUnityDefault(xml.TitleId)) notes.Add(TitleId.DefaultWarning + " Change it on the Build Settings page.");
            if (DefaultMeta.In(build.Folder) is { Count: > 0 } placeholders) notes.Add($"It still has the SDK's {string.Join(", ", placeholders)}, which Unity puts in every build.");
            if (gameFolder is not null && TitleId.Differences(gameFolder, xml) is { Count: > 0 } differ)
                notes.Add($"The Unity project has another {string.Join(", ", differ)}: Unity's next build would get that. Build Settings can put the build's in the project.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (retail)
        {
            notes.Add($"Then packs it again for a retail Wii U, in {RetailPacker.FolderName}\\{Path.GetFileName(RetailFolder)}" + (Directory.Exists(RetailFolder) ? ", which is replaced." : "."));
            notes.Add("Like CafeSDKDeluxe's, it installs on a Wii U with signature patches (custom firmware)." + (kind == ImageKind.Update ? " Install it over the retail image of the base." : ""));
        }
        if (released is not null)
        {
            if (!File.Exists(BaseWumad)) notes.Add($"{released.Name} has no {Path.GetFileName(BaseWumad)}, so it is made first, from the files as they are now.");
            else if (released.Built > File.GetLastWriteTime(BaseWumad!)) notes.Add($"{released.Name} was built again after its {Path.GetFileName(BaseWumad)} was made. The update is made against that master.");
            if (released.Rpx != build.Rpx) notes.Add($"The base's program is {released.Rpx}, the new build's {build.Rpx}.");
        }
        try
        {
            var (bytes, _, debug) = BuildContents.Measure(build.Folder, default);
            var need = (bytes - debug) * 2 + (released is not null && !File.Exists(BaseWumad) ? bytes - debug : 0);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(build.Folder))!).AvailableFreeSpace;
            if (free < need) notes.Add($"It can take up to {Ui.ShowSize(need)}, but only {Ui.ShowSize(free)} is free.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return notes;
    }

    /// <summary>Does it all; the image's folder. What was there before is only replaced when the new image is right.</summary>
    /// <exception cref="OperationCanceledException">Stopped by the user.</exception>
    /// <exception cref="InvalidOperationException">A step didn't work.</exception>
    public string Run(CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.Combine(build.Folder, "temp"));
        try
        {
            return Make(cancel);
        }
        catch (Exception e)
        {
            Put(e is OperationCanceledException ? "Stopped." : "Failed: " + e.Message);
            throw;
        }
        finally
        {
            string text;
            lock (log) text = log.ToString();
            try { File.WriteAllText(LogFile, text); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private string Make(CancellationToken cancel)
    {
        var root = SdkRoot!;
        var xml = BuildXml.Read(build.Folder);
        if (released is not null) xml.MatchBase(BuildXml.Read(released.Folder));
        xml.Set(options);
        var (titleId, version) = (xml.TitleId, xml.TitleVersion);
        Say("Writing app.xml and meta.xml");
        cancel.ThrowIfCancellationRequested();
        var backup = xml.Save();
        foreach (var change in xml.Changes) Put("  " + change);
        Put(backup is null ? "  Nothing to change." : $"  Originals saved in {Path.GetRelativePath(build.Folder, backup)}");

        if (released is not null && !File.Exists(BaseWumad))
        {
            Say($"Making the master of {released.Name}");
            using var baseWork = new WorkFolder(released);
            var made = Path.Combine(baseWork.Folder, Path.GetFileName(BaseWumad)!);
            Master(root, released, baseWork, cancel, "archive", "-r", RpxPath(released), "-o", WithoutExtension(made));
            NeedsFile(made, "master");
            Retry(() => File.Move(made, BaseWumad!));
            Put($"  {BaseWumad} ({Ui.ShowSize(new FileInfo(BaseWumad!).Length)}). Keep it: later updates are made against it.");
        }

        if (MetaVideos.Problem(build.Folder, titleId) is { } problem) throw new InvalidOperationException(problem);
        using var work = new WorkFolder(build);
        var wumad = Path.Combine(work.Folder, Name + ".wumad");
        if (released is null)
        {
            Say("Making the master");
            Master(root, build, work, cancel, "archive", "-r", RpxPath(build), "-o", WithoutExtension(wumad));
        }
        else
        {
            Say($"Comparing with {released.Name} and making the update");
            Master(root, build, work, cancel, "patch", "-p", BaseWumad!, "-r", RpxPath(build), "-o", WithoutExtension(wumad));
            PutDifferences(Path.ChangeExtension(wumad, ".diff"));
        }
        NeedsFile(wumad, "master");

        Say("Making the installable image");
        var images = Directory.CreateDirectory(Path.Combine(work.Folder, "image")).FullName;
        Master(root, build, work, cancel, "installimage", "-i", wumad, "-o", images);

        Say("Checking the image");
        var imageFolders = Directory.GetDirectories(images);
        if (imageFolders.Length != 1) throw new InvalidOperationException($"The SDK made {imageFolders.Length} images instead of one.");
        var (foundId, foundVersion) = ReadTmd(Path.Combine(imageFolders[0], "title.tmd"));
        var wantedId = kind == ImageKind.Download ? titleId : "0005000E" + titleId[8..];
        if (!foundId.Equals(wantedId, StringComparison.OrdinalIgnoreCase) || foundVersion != version)
            throw new InvalidOperationException($"The image is {foundId} v{foundVersion} instead of {wantedId} v{version}.");
        cancel.ThrowIfCancellationRequested();

        Directory.CreateDirectory(OutputFolder);
        var image = Path.Combine(OutputFolder, Path.GetFileName(imageFolders[0]));
        Retry(() => { if (Directory.Exists(image)) Directory.Delete(image, recursive: true); });
        Retry(() => Directory.Move(imageFolders[0], image));
        Retry(() => File.Move(wumad, Wumad, overwrite: true));
        var diff = Path.ChangeExtension(wumad, ".diff");
        if (File.Exists(diff)) Retry(() => File.Move(diff, Path.ChangeExtension(Wumad, ".diff"), overwrite: true));

        var size = new DirectoryInfo(image).EnumerateFiles().Sum(f => f.Length);
        Put("");
        Put($"{(kind == ImageKind.Download ? "Download image" : "Update image")}: {foundId}, version {foundVersion} (0x{foundVersion:X4}), {Ui.ShowSize(size)}");
        Put("  " + image);
        if (!retail)
        {
            Put("Copy that folder to sd:/install/ and install it." + (kind == ImageKind.Update ? " Then start the game, not the update." : ""));
            return image;
        }
        Put("  That one is for a devkit (CAT-R, CAT-DEV).");
        return MakeRetail(image, foundId, foundVersion, cancel);
    }

    // ------------------------------------------------------------ retail

    private string MakeRetail(string image, string id, int version, CancellationToken cancel)
    {
        var tools = AppPaths.Deluxe(gameFolder) ?? throw new InvalidOperationException(AppPaths.DeluxeMissing);
        var commonKey = AppPaths.CommonKey ?? throw new InvalidOperationException(AppPaths.KeyMissing);
        string cdecrypt = Path.Combine(tools, RetailPacker.Tools[0]), cnuspacker = Path.Combine(tools, RetailPacker.Tools[1]);
        var gameId = "00050000" + id[8..];
        using var work = new WorkFolder(build, "make-retail");
        var packed = Path.Combine(work.Folder, "packed");

        void RunTool(string tool, string what, params string[] arguments)
        {
            lock (log) log.AppendLine($"> {Path.GetFileName(tool)} {RetailPacker.Hide(string.Join(' ', arguments))}");
            var exit = RetailPacker.Run(tool, arguments, Tell, cancel);
            if (exit != 0) throw new InvalidOperationException($"{Path.GetFileName(tool)} couldn't {what} ({exit}). The details are in {LogFile}");
        }
        // A retail package of the files, with the key CafeSDKDeluxe gives the game.
        void Pack(string from, string to) =>
            RunTool(cnuspacker, "pack it", "-in", from, "-out", to, "-encryptionKey", Convert.ToHexString(RetailPacker.TitleKey(gameId)), "-encryptKeyWith", commonKey, "-tID", gameId);

        var plain = Path.Combine(work.Folder, "decrypted");
        if (kind == ImageKind.Download)
        {
            Say("Decrypting the image with cdecrypt");
            RunTool(cdecrypt, "decrypt the image", image, plain);
            if (!File.Exists(Path.Combine(plain, "code", "app.xml"))) throw new InvalidOperationException("cdecrypt didn't extract the image's code\\app.xml.");
            Say("Packing it for a retail Wii U with cnuspacker");
            Pack(plain, packed);
        }
        else
        {
            // Only its ticket, certificates and TMD signature are used.
            Say("Making the retail ticket with cnuspacker");
            var stub = Path.Combine(work.Folder, "stub");
            foreach (var part in new[] { "code", "meta", "content" }) Directory.CreateDirectory(Path.Combine(stub, part));
            foreach (var file in new[] { "app.xml", "cos.xml" }) File.Copy(Path.Combine(build.Folder, "code", file), Path.Combine(stub, "code", file));
            File.Copy(Path.Combine(build.Folder, "meta", "meta.xml"), Path.Combine(stub, "meta", "meta.xml"));
            File.WriteAllText(Path.Combine(stub, "content", "stub.txt"), "stub");
            var template = Path.Combine(work.Folder, "template");
            Pack(stub, template);
            RepackUpdate(image, template, packed, id, gameId, cancel);
        }

        Say("Checking the retail image");
        var (foundId, foundVersion) = ReadTmd(Path.Combine(packed, "title.tmd"));
        if (!foundId.Equals(id, StringComparison.OrdinalIgnoreCase) || foundVersion != version)
            throw new InvalidOperationException($"The retail image is {foundId} v{foundVersion} instead of {id} v{version}.");
        foreach (var file in new[] { "title.tmd", "title.tik" })
            if (!RetailPacker.Issuer(File.ReadAllBytes(Path.Combine(packed, file))).StartsWith("Root-CA00000003", StringComparison.Ordinal))
                throw new InvalidOperationException($"The retail image's {file} isn't a retail one.");
        // cdecrypt opens it as a retail console would, and must find the same files as in the devkit image.
        var check = Path.Combine(work.Folder, "check");
        RunTool(cdecrypt, "open the retail image", Copy(packed, Path.Combine(work.Folder, "copy")), check);
        if (kind == ImageKind.Update) RunTool(cdecrypt, "open the devkit image", Copy(image, Path.Combine(work.Folder, "copy-devkit")), plain);
        var (got, wanted) = (RetailPacker.Tree(check), RetailPacker.Tree(plain));
        if (got.Count == 0 || !got.SequenceEqual(wanted))
        {
            var differ = wanted.Keys.Union(got.Keys).Where(k => !got.TryGetValue(k, out var a) || !wanted.TryGetValue(k, out var b) || a != b).Take(5);
            throw new InvalidOperationException($"The retail image doesn't have the same files as the devkit one: {string.Join(", ", differ)}");
        }
        Put($"  cdecrypt finds the same {got.Count} files in both.");
        cancel.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetDirectoryName(RetailFolder)!);
        Retry(() => { if (Directory.Exists(RetailFolder)) Directory.Delete(RetailFolder, recursive: true); });
        Retry(() => Directory.Move(packed, RetailFolder));
        var size = new DirectoryInfo(RetailFolder).EnumerateFiles().Sum(f => f.Length);
        Put("");
        Put($"Retail {(kind == ImageKind.Download ? "Download" : "Update")} image: {foundId}, version {foundVersion} (0x{foundVersion:X4}), {Ui.ShowSize(size)}");
        Put("  " + RetailFolder);
        Put("Copy that folder to sd:/install/ and install it on a Wii U with signature patches" + (kind == ImageKind.Update ? ", over the retail image of the base. Then start the game, not the update." : "."));
        return RetailFolder;
    }

    /// <summary>
    /// The SDK's update with the retail encryption: its file table and hashes stay, so it still links to the game's files.
    /// The ticket and certificates are the template's, under the update's ID.
    /// </summary>
    private void RepackUpdate(string image, string template, string packed, string id, string gameId, CancellationToken cancel)
    {
        Say("Encrypting the update for a retail Wii U");
        var devKey = File.ReadAllBytes(Path.Combine([SdkRoot!, .. RetailPacker.DevKey]));
        var tmd = File.ReadAllBytes(Path.Combine(image, "title.tmd"));
        var devTicket = File.ReadAllBytes(Path.Combine(image, "title.tik"));
        if (devTicket.Length < 0x1E4 || tmd.Length < 0xB04) throw new InvalidOperationException("The SDK's title.tik or title.tmd is too short.");
        var devTitleKey = RetailPacker.OpenTicket(devTicket, devKey);
        var retailTmd = File.ReadAllBytes(Path.Combine(template, "title.tmd"));
        var ticket = File.ReadAllBytes(Path.Combine(template, "title.tik"));
        if (retailTmd.Length < 0x180 || ticket.Length < 0x1E4) throw new InvalidOperationException("cnuspacker's title.tik or title.tmd is too short.");
        var fst = RetailPacker.Decrypt(RetailPacker.KeyUnder(gameId, gameId), File.ReadAllBytes(Path.Combine(template, "00000000.app")), 0, false);
        if (fst.Length < 3 || Encoding.ASCII.GetString(fst, 0, 3) != "FST") throw new InvalidOperationException("cnuspacker's package doesn't have the key CafeSDKDeluxe gives this game.");
        var key = RetailPacker.KeyUnder(gameId, id);
        Directory.CreateDirectory(packed);
        int count = BinaryPrimitives.ReadUInt16BigEndian(tmd.AsSpan(0x1DE));
        if (tmd.Length < 0xB04 + count * 0x30) throw new InvalidOperationException("The SDK's title.tmd is too short for its contents.");
        for (var i = 0; i < count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var record = 0xB04 + i * 0x30;
            var name = Convert.ToHexString(tmd.AsSpan(record, 4)).ToLowerInvariant();
            int index = BinaryPrimitives.ReadUInt16BigEndian(tmd.AsSpan(record + 4));
            var hashed = (tmd[record + 7] & 2) != 0;
            var size = BinaryPrimitives.ReadInt64BigEndian(tmd.AsSpan(record + 8));
            Doing?.Invoke(now, $"content {name} ({i + 1} of {count})");
            var plain = RetailPacker.Decrypt(devTitleKey, File.ReadAllBytes(Path.Combine(image, name + ".app")), index, hashed);
            byte[]? h3 = null;
            if (hashed)
            {
                h3 = File.ReadAllBytes(Path.Combine(image, name + ".h3"));
                File.WriteAllBytes(Path.Combine(packed, name + ".h3"), h3);
            }
            if (!RetailPacker.Check(plain, size, hashed, h3, tmd.AsSpan(record + 16, 20))) throw new InvalidOperationException($"Content {name} doesn't match the hash in the SDK's TMD.");
            File.WriteAllBytes(Path.Combine(packed, name + ".app"), RetailPacker.Encrypt(key, plain, index, hashed));
        }
        Put($"  All {count} contents match the SDK's hashes.");
        Array.Copy(retailTmd, tmd, 0x180);      // the signature and issuer
        File.WriteAllBytes(Path.Combine(packed, "title.tmd"), tmd);
        Convert.FromHexString(id).CopyTo(ticket, 0x1DC);
        File.WriteAllBytes(Path.Combine(packed, "title.tik"), ticket);
        File.Copy(Path.Combine(template, "title.cert"), Path.Combine(packed, "title.cert"));
    }

    /// <summary>cdecrypt can write next to what it opens, so it gets a copy.</summary>
    private static string Copy(string folder, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(folder)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        return to;
    }

    // makecfmaster ends with 0 even when a file it was told to use isn't there, so the results are checked too.
    private void Master(string root, UnityBuild b, WorkFolder work, CancellationToken cancel, params string[] arguments)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Tool(root)) { WorkingDirectory = root };
        foreach (var argument in arguments.Concat(["-w", work.Folder])) start.ArgumentList.Add(argument);
        var tools = Path.Combine(root, "system", "bin", "tool");
        var temp = Environment.GetEnvironmentVariable("CAFE_TEMP") is { Length: > 0 } set ? set : Path.Combine(root, "temp");
        Directory.CreateDirectory(temp);
        foreach (var (key, value) in new[]
        {
            ("CAFE_BOOT_MODE", "NAND"), ("USE_CAFEX", "1"), ("CAFE_ROOT", root), ("CAFE_TEMP", temp),
            ("CAFE_DATA_DIR", Path.Combine(b.Folder, "data")), ("CAFE_CONTENT_DIR", Path.Combine(b.Folder, "content")), ("CAFE_META_DIR", Path.Combine(b.Folder, "meta")),
            ("CAFE_SAVE_DIR", root + "/save"), ("CAFE_SLC_DIR", root + "/data/slc"), ("CAFE_MLC_DIR", root + "/data/mlc"),
            ("PATH", $"{tools};{Path.Combine(tools, "mastering")};{Environment.GetEnvironmentVariable("PATH")}")
        }) start.Environment[key] = value;

        using var layout = arguments[0] == "installimage" ? null : MetaVideos.Layout(b.Folder, b.Rpx!, root, Put);
        lock (log) log.AppendLine($"> makecfmaster {string.Join(' ', start.ArgumentList)}");
        var exit = ProcessRunner.Run(start, Tell, cancel);
        if (exit != 0) throw new InvalidOperationException($"makecfmaster {arguments[0]} failed ({exit}). The details are in {LogFile}");
    }

    private string now = "";

    private void Say(string what)
    {
        now = what;
        Doing?.Invoke(what, "");
        Put(what);
    }

    private void Put(string line)
    {
        lock (log) log.AppendLine(line);
        Line?.Invoke(line);
    }

    // The tools write thousands of lines: the log file gets them, the screen only what is happening.
    private void Tell(string? line)
    {
        if (line is null) return;
        line = line.Trim();
        // A hash line for every MB or so.
        if (!line.StartsWith("Info: [Hash", StringComparison.Ordinal)) lock (log) log.AppendLine("    " + line);
        if (line.Length > 0 && !line.StartsWith("---", StringComparison.Ordinal) && !line.StartsWith("===", StringComparison.Ordinal))
            Doing?.Invoke(now, line.StartsWith("Info: ", StringComparison.Ordinal) ? line[6..] : line);
    }

    private void PutDifferences(string file)
    {
        if (!File.Exists(file)) return;
        var lines = File.ReadLines(file).Where(l => l.Length > 2 && "!+-".Contains(l[0]) && l[1] == ' ').ToArray();
        Put($"  {lines.Count(l => l[0] == '!')} files changed, {lines.Count(l => l[0] == '+')} added, {lines.Count(l => l[0] == '-')} removed");
        foreach (var line in lines.Take(200))
            Put($"    {line[0]} {Regex.Replace(line[2..], @"^\S+\s+\S+\s+\S+\s+\S+\s+", "").Trim()}");
        if (lines.Length > 200) Put($"    … and {lines.Length - 200} more, in {Path.GetFileName(file)}");
    }

    private static (string Id, int Version) ReadTmd(string file)
    {
        if (!File.Exists(file)) throw new InvalidOperationException("The image has no title.tmd.");
        var tmd = File.ReadAllBytes(file);
        if (tmd.Length < 0x1DE) throw new InvalidOperationException("The image's title.tmd is too short.");
        return (Convert.ToHexString(tmd.AsSpan(0x18C, 8)), BinaryPrimitives.ReadUInt16BigEndian(tmd.AsSpan(0x1DC)));
    }

    private static void NeedsFile(string file, string what)
    {
        if (new FileInfo(file) is not { Exists: true, Length: > 0 }) throw new InvalidOperationException($"The SDK didn't make the {what}.");
    }

    // A virus scanner can hold a file that was just made.
    private static void Retry(Action action)
    {
        for (var n = 0; ; n++)
        {
            try { action(); return; }
            catch (Exception e) when (n < 10 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(300); }
        }
    }

    private static string RpxPath(UnityBuild b) => Path.Combine(b.Folder, "code", b.Rpx!);
    private static string WithoutExtension(string file) => Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file));
    private static bool SameFolder(string a, string b) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    private static int Count(UnityBuild b) => Directory.EnumerateFiles(Path.Combine(b.Folder, "content"), "*", SearchOption.AllDirectories).Count();

    /// <summary>A folder of this app's own in the build's temp folder; gone when the work is done.</summary>
    private sealed class WorkFolder : IDisposable
    {
        public WorkFolder(UnityBuild b, string name = WorkName)
        {
            Folder = Path.Combine(b.Folder, "temp", name);
            Retry(Delete);
            Directory.CreateDirectory(Folder);
        }

        public string Folder { get; }

        private void Delete() { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }

        public void Dispose()
        {
            try { Retry(Delete); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
