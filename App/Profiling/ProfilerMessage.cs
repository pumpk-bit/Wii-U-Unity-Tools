using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WiiUUnityTools;

/// <summary>A message between the Editor and the player, as it's on the wire.</summary>
internal static class ProfilerMessage
{
    public const uint Magic = 0x67A54E8F;
    public const int HeadSize = 24, MostSize = 64 << 20;
    public static readonly byte[] Frame = Convert.FromHexString("8177d85c95b4b4f4f6cfff3be01ea008");
    private static readonly byte[][] Logs = [Convert.FromHexString("add2ded38d642fdc47106f3a9a7e1471"), Convert.FromHexString("30ada49362f40ab8c6a1100b26a50bed")];

    public static bool IsLog(ReadOnlySpan<byte> id) => id.SequenceEqual(Logs[0]) || id.SequenceEqual(Logs[1]);

    /// <summary>A log message's text, after its type.</summary>
    public static string LogText(ReadOnlySpan<byte> payload)
    {
        if (payload.Length <= 4) return "";
        var text = payload[4..];
        var end = text.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? text : text[..end]).Trim();
    }

    /// <summary>The messages of a recording. What isn't whole at its end is left out.</summary>
    /// <exception cref="InvalidDataException">It isn't one.</exception>
    public static IEnumerable<(byte[] Id, byte[] Payload, long At)> Read(Stream file)
    {
        var head = new byte[HeadSize];
        while (file.ReadAtLeast(head, HeadSize, throwOnEndOfStream: false) == HeadSize)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(head) != Magic) throw new InvalidDataException($"not a recording, or damaged at byte {file.Position - HeadSize}");
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(20));
            if (size > MostSize) throw new InvalidDataException($"damaged at byte {file.Position - HeadSize}");
            var payload = new byte[size];
            if (file.ReadAtLeast(payload, payload.Length, throwOnEndOfStream: false) < payload.Length) yield break;
            yield return (head[4..20], payload, file.Position);
        }
    }
}
