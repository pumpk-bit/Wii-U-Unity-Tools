using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WiiUUnityTools;

/// <summary>What to write into a build's XML files. Null leaves a value as it is.</summary>
internal sealed record TitleOptions
{
    public int? TitleVersion { get; init; }
    public string? TitleId { get; init; }
    /// <summary>Without it, a new title ID sets the group that belongs to it.</summary>
    public uint? GroupId { get; init; }
    public string? OsVersion { get; init; }
    /// <summary>Names by their tag in meta.xml, such as longname_en.</summary>
    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();
    /// <summary>Decimal numbers by their tag in meta.xml, such as pc_esrb.</summary>
    public IReadOnlyDictionary<string, uint> Numbers { get; init; } = new Dictionary<string, uint>();
    public string? ProductCode { get; init; }
    public string? CompanyCode { get; init; }
    public uint? Region { get; init; }
    public ulong? CommonSaveSize { get; init; }
    public ulong? AccountSaveSize { get; init; }
    public bool? SdCard { get; init; }
    public bool? OverlayArena { get; init; }
    public uint? MaxCodeSize { get; init; }
}

/// <summary>A build's code/app.xml, meta/meta.xml and code/cos.xml. Everything that isn't changed keeps its exact bytes.</summary>
internal sealed class BuildXml
{
    /// <summary>Where the XML files (and, after a title ID change, the Unity project's ProjectSettings.asset) are kept before a change.</summary>
    public const string XmlBackupFolder = "_XmlBackup";
    /// <summary>The region bits of meta.xml's region, with their names.</summary>
    public static readonly (string Name, uint Bit)[] Regions = [("Japan", 1), ("America", 2), ("Europe", 4), ("China", 16), ("Korea", 32), ("Taiwan", 64)];

    /// <summary>A region value in words: "All", the region names, or the number when no known bit is set.</summary>
    public static string DescribeRegions(uint region)
    {
        var names = Regions.Where(r => (region & r.Bit) != 0).Select(r => r.Name).ToArray();
        return names.Length == Regions.Length ? "All" : names.Length > 0 ? string.Join(", ", names) : $"0x{region:X8}";
    }

    public static readonly string[] Languages = ["ja", "en", "fr", "de", "it", "es", "zhs", "ko", "nl", "pt", "ru", "zht"];

    // The file system's permissions are group 11. The SDK's default has no SD card.
    private const string FsMask = @"(?<a><group\b[^>]*>\s*11\s*</group>\s*<mask\b[^>]*>\s*)(?<v>[0-9A-Fa-f]{16})(?=\s*</mask>)";
    private const string FsAll = "FFFFFFFFFFFFFFFF", FsDefault = "0000000030BB3001";
    /// <summary>The code area is 224 MB.</summary>
    public const uint MostCode = 0x0E000000;

    private readonly string folder;
    private readonly CafeXmlFile app;
    private readonly CafeXmlFile meta;
    private readonly CafeXmlFile cos;

    private BuildXml(string folder)
    {
        this.folder = folder;
        app = new CafeXmlFile(Path.Combine(folder, "code", "app.xml"));
        meta = new CafeXmlFile(Path.Combine(folder, "meta", "meta.xml"));
        cos = new CafeXmlFile(Path.Combine(folder, "code", "cos.xml"));
    }

    /// <exception cref="InvalidDataException">A file isn't what it should be.</exception>
    /// <exception cref="IOException">A file can't be read.</exception>
    public static BuildXml Read(string buildFolder) => new(buildFolder);

    public int TitleVersion => int.TryParse(app.Get("title_version"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)
        ? number : throw new InvalidDataException("code/app.xml: title_version isn't a number");
    public string TitleId => app.Get("title_id").ToUpperInvariant() is { Length: 16 } id && id.All(char.IsAsciiHexDigit)
        ? id : throw new InvalidDataException("code/app.xml: title_id isn't 16 hex digits");
    public string OsVersion => app.Get("os_version").ToUpperInvariant();
    public uint GroupId => uint.TryParse(app.Get("group_id"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)
        ? number : throw new InvalidDataException("code/app.xml: group_id isn't a hex number");
    public string ReservedFlag6 => meta.Get("reserved_flag6");
    public string ProductCode => meta.Get("product_code");
    public string CompanyCode => meta.Get("company_code");
    public uint Region => (uint)Hex("region");
    public ulong CommonSaveSize => Hex("common_save_size");
    public ulong AccountSaveSize => Hex("account_save_size");

    /// <summary>The names the file has of a kind ("longname", "shortname" or "publisher"), by their tag.</summary>
    public Dictionary<string, string> Names(string kind) => Languages.Select(l => $"{kind}_{l}").Where(meta.Has).ToDictionary(t => t, meta.Get);

    /// <summary>A decimal number of meta.xml, or null when it isn't there.</summary>
    public uint? Number(string tag) => meta.Has(tag) && uint.TryParse(meta.Get(tag), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>Whether the title may use the SD card; null when its permissions are neither the SDK's nor all.</summary>
    public bool? SdCard => cos.Find(FsMask)?.ToUpperInvariant() switch { FsAll => true, FsDefault => false, _ => null };
    public bool HasSdCard => cos.Find(FsMask) is not null;
    public bool? OverlayArena => cos.Has("overlay_arena") && CosHex("overlay_arena") is { } number ? number != 0 : null;
    public uint? MaxCodeSize => cos.Has("max_codesize") ? CosHex("max_codesize") : null;

    private uint? CosHex(string tag) => uint.TryParse(cos.Get(tag), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>The most bytes a name can have (the last one of its field ends the text).</summary>
    public int NameLimit(string kind) => Languages.Select(l => $"{kind}_{l}").Where(meta.Has).Select(meta.Length).DefaultIfEmpty(1).Min() - 1;

    public void Set(TitleOptions options)
    {
        if (options.TitleVersion is { } version)
        {
            SetHex(app, "title_version", (ulong)version, 4);
            SetText(meta, "title_version", version.ToString(CultureInfo.InvariantCulture));
        }
        if (options.GroupId is { } given)
            foreach (var xml in new[] { app, meta }) SetHex(xml, "group_id", given, 8);
        else if (options.TitleId is not null && HasOtherId(options.TitleId))
        {
            // A title's group is its unique ID, the middle five digits, as retail titles have it.
            var group = Convert.ToUInt64(options.TitleId, 16) >> 8 & 0xFFFFF;
            foreach (var xml in new[] { app, meta }) SetHex(xml, "group_id", group, 8);
        }
        foreach (var xml in new[] { app, meta })
        {
            if (options.TitleId is not null) SetHexText(xml, "title_id", options.TitleId);
            if (options.OsVersion is not null) SetHexText(xml, "os_version", options.OsVersion);
        }
        foreach (var (tag, name) in options.Names) SetText(meta, tag, name);
        foreach (var (tag, number) in options.Numbers) SetText(meta, tag, number.ToString(CultureInfo.InvariantCulture));
        if (options.ProductCode is not null) SetText(meta, "product_code", options.ProductCode);
        if (options.CompanyCode is not null) SetText(meta, "company_code", options.CompanyCode);
        if (options.Region is { } region) SetHex(meta, "region", region, 8);
        if (options.CommonSaveSize is { } common) SetHex(meta, "common_save_size", common, 16);
        if (options.AccountSaveSize is { } account) SetHex(meta, "account_save_size", account, 16);
        if (options.SdCard is { } sd && SdCard != sd) cos.Replace(FsMask, sd ? FsAll : FsDefault, "file system permissions");
        if (options.OverlayArena is { } arena && OverlayArena != arena) SetHex(cos, "overlay_arena", arena ? 1u : 0, 8);
        if (options.MaxCodeSize is { } code) SetHex(cos, "max_codesize", code, 8);
    }

    /// <summary>What an update shares with the released game: its ID, system version and kind of title.</summary>
    public void MatchBase(BuildXml released)
    {
        var otherId = HasOtherId(released.TitleId);
        foreach (var xml in new[] { app, meta })
        {
            SetHexText(xml, "title_id", released.TitleId);
            // The game's own group, whatever it is.
            if (otherId) SetHexText(xml, "group_id", released.app.Get("group_id"));
            SetHexText(xml, "os_version", released.OsVersion);
        }
        SetHexText(app, "app_type", "80000000");
        SetText(meta, "reserved_flag6", released.ReservedFlag6);
    }

    /// <summary>The changes made since reading, for the log.</summary>
    public IEnumerable<string> Changes => new[] { app, meta, cos }.SelectMany(x => x.Changes.Select(c => $"{Path.GetFileName(x.Path)}: {c}"));

    /// <summary>Saves the originals, then the changed files. The folder the originals went to, or null when nothing changed.</summary>
    public string? Save()
    {
        var changed = new[] { app, meta, cos }.Where(x => x.Changes.Count > 0).ToArray();
        if (changed.Length == 0) return null;

        var backup = BuildFiles.NewBackup(folder, XmlBackupFolder);
        foreach (var xml in new[] { app, meta, cos }) File.WriteAllBytes(Path.Combine(backup, Path.GetFileName(xml.Path)), xml.Original);

        var written = new List<CafeXmlFile>();
        try
        {
            foreach (var xml in changed)
            {
                SafeFile.Write(xml.Path, xml.Bytes, backup);
                written.Add(xml);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not one new file with one old one.
            try
            {
                foreach (var xml in written) SafeFile.Write(xml.Path, xml.Original, backup);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{e.Message} The original files are in {backup}.", e);
            }
            throw;
        }
        return backup;
    }

    private ulong Hex(string tag) => ulong.TryParse(meta.Get(tag), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)
        ? number : throw new InvalidDataException($"meta/meta.xml: {tag} isn't a hex number");

    private bool HasOtherId(string id) => new[] { app, meta }.Any(x => !x.Get("title_id").Equals(id, StringComparison.OrdinalIgnoreCase));

    private static void SetText(CafeXmlFile xml, string tag, string value)
    {
        if (xml.Get(tag) != value) xml.Set(tag, value);
    }

    private static void SetHexText(CafeXmlFile xml, string tag, string value)
    {
        if (!xml.Get(tag).Equals(value, StringComparison.OrdinalIgnoreCase)) xml.Set(tag, value);
    }

    private static void SetHex(CafeXmlFile xml, string tag, ulong value, int digits)
    {
        if (!ulong.TryParse(xml.Get(tag), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var now) || now != value)
            xml.Set(tag, value.ToString("X" + digits, CultureInfo.InvariantCulture));
    }
}

/// <summary>One of Cafe's flat XML files, changed as text so that the rest stays as it was.</summary>
internal sealed class CafeXmlFile
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string name;
    private readonly Dictionary<string, XElement> elements = [];
    private string text;

    public CafeXmlFile(string path)
    {
        Path = path;
        name = $"{System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path))}/{System.IO.Path.GetFileName(path)}";
        Original = File.ReadAllBytes(path);
        try
        {
            text = Utf8.GetString(Original);
            foreach (var element in XDocument.Parse(text.TrimStart('﻿')).Root!.Elements()) elements[element.Name.LocalName] = element;
        }
        catch (Exception e) when (e is ArgumentException or XmlException) { throw new InvalidDataException($"{name} can't be read: {e.Message}"); }
    }

    public string Path { get; }
    public byte[] Original { get; }
    public List<string> Changes { get; } = [];
    public byte[] Bytes => Utf8.GetBytes(text);

    public bool Has(string tag) => elements.ContainsKey(tag);

    public string Get(string tag) => elements.TryGetValue(tag, out var element) ? element.Value : throw new InvalidDataException($"{name} has no {tag}");

    public int Length(string tag) => int.TryParse(elements[tag].Attribute("length")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var length) && length > 0 ? length : int.MaxValue;

    public void Set(string tag, string value)
    {
        var before = Get(tag);
        var found = Regex.Matches(text, $@"<{tag}(?<a>(\s[^<>]*?)?)\s*(/>|>[^<]*</{tag}\s*>)");
        if (found.Count != 1) throw new InvalidDataException($"{name}: {tag} can't be changed ({found.Count} found)");
        var match = found[0];
        text = text[..match.Index] + $"<{tag}{match.Groups["a"].Value}>{Escape(value)}</{tag}>" + text[(match.Index + match.Length)..];
        elements[tag].Value = value;
        Changes.Add($"{tag} {Shown(before)} → {Shown(value)}");
    }

    /// <summary>The "v" of the only place that matches, or null.</summary>
    public string? Find(string pattern) => Regex.Matches(text, pattern) is [var match] ? match.Groups["v"].Value : null;

    /// <summary>Replaces the "v" of the only place that matches, which is right after its "a".</summary>
    public void Replace(string pattern, string value, string shown)
    {
        var before = Find(pattern) ?? throw new InvalidDataException($"{name}: the {shown} can't be changed");
        text = Regex.Replace(text, pattern, m => m.Groups["a"].Value + value);
        Changes.Add($"{shown} {before} → {value}");
    }

    private static string Escape(string value) => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Shown(string value) => value == "" ? "(empty)" : value.Replace('\n', ' ');
}
