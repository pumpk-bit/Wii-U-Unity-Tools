using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>
/// Retail images, for any Wii U with signature patches, made the way CafeSDKDeluxe makes them (MIT, Chloé 2023):
/// its cdecrypt.exe and cnuspacker.exe, the common key the user gives, and the title key it derives from the title ID.
/// </summary>
/// <remarks>
/// A Download Image is decrypted with cdecrypt and packed again with cnuspacker. Unlike CafeSDKDeluxe, cnuspacker is
/// let read app.xml, so that the title version and the other settings stay.
/// cnuspacker can't make updates (it writes the game's ID and a file table without the links to the game's files), so
/// an Update Image keeps the SDK's files and hashes, and only gets the retail encryption and headers. Those come from a
/// small package cnuspacker makes for the game.
/// </remarks>
internal static class RetailPacker
{
    public const string FolderName = "RetailBuilds";
    public const string DeluxeName = "CafeSDKDeluxe";
    public const string KeyVariable = "WIIU_COMMON_KEY";
    public static readonly string[] Tools = ["cdecrypt.exe", "cnuspacker.exe"];
    public static readonly string[] DevKey = ["system", "bin", "tool", "mastering", "resources", "makemaster", "tik_sys.bin"];

    // The MD5 of the key in capitals, as CafeSDKDeluxe checks it. Not the key.
    private const string KeyCheck = "35ac5994972279331d97094fa2fb97fc";

    public static bool IsCommonKey(string? hex)
    {
        if (hex is null) return false;
        hex = hex.Trim();
        return Regex.IsMatch(hex, "^[0-9A-Fa-f]{32}$")
            && Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(hex.ToUpperInvariant()))).Equals(KeyCheck, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The key as kept in the settings: encrypted for this Windows user.</summary>
    public static string Protect(string hex) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.ASCII.GetBytes(hex.Trim().ToUpperInvariant()), null, DataProtectionScope.CurrentUser));

    public static string? Unprotect(string? kept)
    {
        if (string.IsNullOrEmpty(kept)) return null;
        try { return Encoding.ASCII.GetString(ProtectedData.Unprotect(Convert.FromBase64String(kept), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    /// <summary>The title key CafeSDKDeluxe gives a title (from Kii-U-Generator, MIT).</summary>
    public static byte[] TitleKey(string titleId)
    {
        var id = titleId.ToLowerInvariant();
        while (id.StartsWith("00", StringComparison.Ordinal)) id = id[2..];
        var salt = MD5.HashData([.. Convert.FromHexString("fd040105060b111c2d49"), .. Convert.FromHexString(id)]);
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.ASCII.GetBytes("mypass"), salt, 20, HashAlgorithmName.SHA1, 16);
    }

    /// <summary>
    /// The key a package of <paramref name="gameId"/>'s ticket gives under another ID: the wrapped key is decrypted with
    /// the title ID as IV, so another ID changes it by the two IDs xor'ed.
    /// </summary>
    public static byte[] KeyUnder(string gameId, string id)
    {
        var key = TitleKey(gameId);
        byte[] a = Convert.FromHexString(gameId), b = Convert.FromHexString(id);
        for (var i = 0; i < 8; i++) key[i] ^= (byte)(a[i] ^ b[i]);
        return key;
    }

    /// <summary>Whether the folder has both tools.</summary>
    public static bool HasTools(string? folder) => folder is not null && Tools.All(t => File.Exists(Path.Combine(folder, t)));

    // ------------------------------------------------------------ contents

    private const int Block = 0x10000, Header = 0x400, Data = 0xFC00;

    private static byte[] Cbc(byte[] key, byte[] iv, bool encrypt, ReadOnlySpan<byte> data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return encrypt ? aes.EncryptCbc(data, iv, PaddingMode.None) : aes.DecryptCbc(data, iv, PaddingMode.None);
    }

    private static byte[] IndexIv(int index) { var iv = new byte[16]; iv[0] = (byte)(index >> 8); iv[1] = (byte)index; return iv; }

    /// <summary>The title key in a ticket, opened with a common key.</summary>
    public static byte[] OpenTicket(byte[] ticket, byte[] commonKey) =>
        Cbc(commonKey, [.. ticket.AsSpan(0x1DC, 8), .. new byte[8]], false, ticket.AsSpan(0x1BF, 16));

    public static byte[] Decrypt(byte[] key, byte[] stored, int index, bool hashed)
    {
        if (!hashed) return Cbc(key, IndexIv(index), false, stored);
        var plain = new byte[stored.Length];
        for (var at = 0; at + Block <= stored.Length; at += Block)
        {
            var b = at / Block;
            Cbc(key, new byte[16], false, stored.AsSpan(at, Header)).CopyTo(plain, at);
            var iv = plain.AsSpan(at + b % 16 * 20, 16).ToArray();
            Cbc(key, iv, false, stored.AsSpan(at + Header, Data)).CopyTo(plain, at + Header);
        }
        return plain;
    }

    public static byte[] Encrypt(byte[] key, byte[] plain, int index, bool hashed)
    {
        if (!hashed) return Cbc(key, IndexIv(index), true, plain);
        var stored = new byte[plain.Length];
        for (var at = 0; at + Block <= plain.Length; at += Block)
        {
            var b = at / Block;
            Cbc(key, new byte[16], true, plain.AsSpan(at, Header)).CopyTo(stored, at);
            Cbc(key, plain.AsSpan(at + b % 16 * 20, 16).ToArray(), true, plain.AsSpan(at + Header, Data)).CopyTo(stored, at + Header);
        }
        return stored;
    }

    /// <summary>Every hash from the data up to the one in the TMD.</summary>
    public static bool Check(byte[] plain, long size, bool hashed, byte[]? h3, ReadOnlySpan<byte> tmdHash)
    {
        if (!hashed)
            return SHA1.HashData(plain).AsSpan().SequenceEqual(tmdHash)
                || size < plain.Length && SHA1.HashData(plain.AsSpan(0, (int)size)).AsSpan().SequenceEqual(tmdHash);
        if (h3 is null || plain.Length % Block != 0 || !SHA1.HashData(h3).AsSpan().SequenceEqual(tmdHash)) return false;
        for (var at = 0; at < plain.Length; at += Block)
        {
            var b = at / Block;
            var d = plain.AsSpan(at);
            if (!SHA1.HashData(d.Slice(Header, Data)).AsSpan().SequenceEqual(d.Slice(b % 16 * 20, 20))) return false;
            if (!SHA1.HashData(d[..0x140]).AsSpan().SequenceEqual(d.Slice(0x140 + b / 16 % 16 * 20, 20))) return false;
            if (!SHA1.HashData(d.Slice(0x140, 0x140)).AsSpan().SequenceEqual(d.Slice(0x280 + b / 256 % 16 * 20, 20))) return false;
            if (b / 4096 * 20 + 20 > h3.Length || !SHA1.HashData(d.Slice(0x280, 0x140)).AsSpan().SequenceEqual(h3.AsSpan(b / 4096 * 20, 20))) return false;
        }
        return true;
    }

    public static string Issuer(byte[] signed)
    {
        var at = BinaryPrimitives.ReadUInt32BigEndian(signed) switch { 0x10000 or 0x10003 => 0x240, 0x10001 or 0x10004 => 0x140, _ => 0x80 };
        return signed.Length < at + 0x40 ? "" : Encoding.ASCII.GetString(signed, at, 0x40).TrimEnd('\0');
    }

    /// <summary>Each file a cdecrypt extraction has, with its SHA-1.</summary>
    public static SortedDictionary<string, string> Tree(string folder) =>
        new(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(folder, f).ToLowerInvariant(),
            f => { using var s = File.OpenRead(f); return Convert.ToHexString(SHA1.HashData(s)); }), StringComparer.Ordinal);

    /// <summary>The tools print the keys; the log and the screen don't get them.</summary>
    public static string Hide(string line) => Regex.Replace(line, "[0-9A-Fa-f]{32}", "(key)");

    /// <summary>Runs a tool of CafeSDKDeluxe; its exit code.</summary>
    public static int Run(string tool, IEnumerable<string> arguments, Action<string> line, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(tool) { WorkingDirectory = Path.GetDirectoryName(tool)! };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return ProcessRunner.Run(start, said => { if (said is not null) line(Hide(said)); }, cancel);
    }
}
