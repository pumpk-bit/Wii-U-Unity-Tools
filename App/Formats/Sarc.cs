using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace WiiUUnityTools;

/// <summary>The archive a Manual.bfma is, and the ones in it.</summary>
internal static class Sarc
{
    private const uint Multiplier = 0x65;
    private const int MostUnpacked = 256 << 20;

    /// <exception cref="InvalidDataException">It isn't an archive, or it's damaged.</exception>
    public static Dictionary<string, byte[]> Read(byte[] data)
    {
        if (data.Length < 0x20 || !data.AsSpan(0, 4).SequenceEqual("SARC"u8)) throw new InvalidDataException("This isn't a SARC archive.");
        var little = data[6] == 0xFF;
        ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
        int I32(int at) => little ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at));
        try
        {
            int files = I32(12), table = U16(4), nodes = table + U16(table + 4), count = U16(table + 6);
            var names = nodes + count * 16;
            names += U16(names + 4);
            var found = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            for (var i = 0; i < count; i++)
            {
                var node = nodes + i * 16;
                var attribute = (uint)I32(node + 4);
                var name = $"{(uint)I32(node):x8}.bin";
                if (attribute >> 24 != 0)
                {
                    var at = names + (int)(attribute & 0xFFFF) * 4;
                    name = Encoding.UTF8.GetString(data, at, Array.IndexOf(data, (byte)0, at) - at);
                }
                found[name] = data[(files + I32(node + 8))..(files + I32(node + 12))];
            }
            return found;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException("The archive is damaged.", e); }
    }

    /// <summary>Big-endian, laid out like retail Manual.bfma files (4-byte alignment, sorted by hash).</summary>
    public static byte[] Write(IReadOnlyDictionary<string, byte[]> files)
    {
        var sorted = files.Select(f => (Hash: Hash(f.Key), Name: f.Key, Data: f.Value)).OrderBy(f => f.Hash).ThenBy(f => f.Name, StringComparer.Ordinal).ToArray();
        var names = new BigEndian();
        var nameAt = new List<uint>();
        foreach (var file in sorted)
        {
            nameAt.Add((uint)names.Length / 4);
            names.Text(file.Name + "\0").Align();
        }
        var start = 0x14 + 0xC + sorted.Length * 16 + 8 + names.Length;
        var position = 0;
        var starts = new List<int>();
        foreach (var file in sorted)
        {
            position = (position + 3) & ~3;
            starts.Add(position);
            position += file.Data.Length;
        }

        var bytes = new BigEndian();
        bytes.Text("SARC").U16(0x14).U16(0xFEFF).U32((uint)(start + position)).U32((uint)start).U16(0x100).U16(0);
        bytes.Text("SFAT").U16(0xC).U16(sorted.Length).U32(Multiplier);
        for (var i = 0; i < sorted.Length; i++)
            bytes.U32(sorted[i].Hash).U32(0x01000000 | nameAt[i]).U32((uint)starts[i]).U32((uint)(starts[i] + sorted[i].Data.Length));
        bytes.Text("SFNT").U16(8).U16(0).Bytes(names.ToArray());
        for (var i = 0; i < sorted.Length; i++) bytes.PadTo(start + starts[i]).Bytes(sorted[i].Data);
        return bytes.ToArray();
    }

    public static byte[] Compress(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var stream = new ZLibStream(packed, CompressionLevel.Optimal)) stream.Write(data);
        return packed.ToArray();
    }

    /// <summary>An archive that may be compressed with zlib, as the ones in a normal manual are.</summary>
    public static Dictionary<string, byte[]> ReadPacked(byte[] data)
    {
        if (data.Length < 2 || data[0] != 0x78) return Read(data);
        using var unpacked = new MemoryStream();
        using (var stream = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress))
        {
            // A damaged or crafted file could unpack to far more than any manual has.
            var buffer = new byte[81920];
            for (int got; (got = stream.Read(buffer)) > 0;)
            {
                if (unpacked.Length + got > MostUnpacked) throw new InvalidDataException("The archive is damaged: it unpacks to more than a manual can have.");
                unpacked.Write(buffer, 0, got);
            }
        }
        return Read(unpacked.ToArray());
    }

    private static uint Hash(string name) => Encoding.UTF8.GetBytes(name).Aggregate(0u, (hash, b) => unchecked(hash * Multiplier + (uint)(sbyte)b));
}
