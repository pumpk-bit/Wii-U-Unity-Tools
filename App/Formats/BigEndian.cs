using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace WiiUUnityTools;

/// <summary>Writes numbers as the Wii U stores them.</summary>
internal sealed class BigEndian
{
    private readonly MemoryStream stream = new();
    private readonly byte[] buffer = new byte[4];

    public int Length => (int)stream.Length;

    public BigEndian U16(int value) { BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)value); stream.Write(buffer, 0, 2); return this; }
    public BigEndian U32(uint value) { BinaryPrimitives.WriteUInt32BigEndian(buffer, value); stream.Write(buffer); return this; }
    public BigEndian F32(float value) { BinaryPrimitives.WriteSingleBigEndian(buffer, value); stream.Write(buffer); return this; }
    public BigEndian Bytes(byte[] value) { stream.Write(value); return this; }
    public BigEndian Text(string value) => Bytes(Encoding.UTF8.GetBytes(value));
    public BigEndian PadTo(int length) { while (stream.Length < length) stream.WriteByte(0); return this; }
    public BigEndian Align() => PadTo((Length + 3) & ~3);
    public byte[] ToArray() => stream.ToArray();
}
