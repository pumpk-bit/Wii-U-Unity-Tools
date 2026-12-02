using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>The textures of layouts (BFLIM): small pictures, in the order the Wii U's graphics chip wants.</summary>
internal static class Bflim
{
    /// <summary>The picture as a PNG, or null when its format isn't known.</summary>
    public static byte[]? ToPng(byte[] file)
    {
        try
        {
            if (file.Length < 0x28) return null;
            var foot = file.AsSpan(file.Length - 0x28);
            if (!foot[..4].SequenceEqual("FLIM"u8) || !foot[0x14..0x18].SequenceEqual("imag"u8)) return null;
            int width = BinaryPrimitives.ReadUInt16BigEndian(foot[0x1C..]), height = BinaryPrimitives.ReadUInt16BigEndian(foot[0x1E..]), format = foot[0x22], tiling = foot[0x23];
            if (width is < 1 or > 4096 || height is < 1 or > 4096) return null;
            var (kind, bytes) = format switch { 0x09 or 0x14 => (0, 4), 0x0C or 0x15 => (1, 8), 0x0D or 0x16 => (2, 16), 0x0E or 0x17 => (3, 16), 0x11 => (5, 16), _ => (-1, 0) };
            if (kind < 0) return null;
            // Compressed ones are of blocks of 4 x 4.
            var block = kind == 0 ? 1 : 4;
            int across = (width + block - 1) / block, down = (height + block - 1) / block;
            if (Untile(file.AsSpan(0, file.Length - 0x28), across, down, bytes, tiling & 31, tiling >> 5) is not { } data) return null;
            var pixels = new int[width * height];
            Span<int> colors = stackalloc int[16];
            for (var y = 0; y < down; y++)
                for (var x = 0; x < across; x++)
                {
                    var from = data.AsSpan((y * across + x) * bytes, bytes);
                    if (kind == 0)
                    {
                        pixels[y * width + x] = from[3] << 24 | from[0] << 16 | from[1] << 8 | from[2];
                        continue;
                    }
                    Block(from, kind, colors);
                    for (var i = 0; i < 16; i++)
                    {
                        int px = x * 4 + i % 4, py = y * 4 + i / 4;
                        if (px < width && py < height) pixels[py * width + px] = colors[i];
                    }
                }
            using var picture = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var bits = picture.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
            picture.UnlockBits(bits);
            using var png = new MemoryStream();
            picture.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
        catch (ArgumentException) { return null; }
    }

    // ------------------------------------------------------------ the order

    private static byte[]? Untile(ReadOnlySpan<byte> data, int across, int down, int bytes, int mode, int swizzle)
    {
        if (mode is not (2 or 4)) return null;
        int pitch = mode == 4 ? (across + 31) / 32 * 32 : (across + Math.Max(8, 32 / bytes) - 1) / Math.Max(8, 32 / bytes) * Math.Max(8, 32 / bytes);
        var rows = mode == 4 ? (down + 15) / 16 * 16 : (down + 7) / 8 * 8;
        if (data.Length < pitch * rows * bytes) return null;
        var linear = new byte[across * down * bytes];
        for (var y = 0; y < down; y++)
            for (var x = 0; x < across; x++)
                data.Slice(mode == 4 ? Macro(x, y, bytes, pitch, swizzle) : Micro(x, y, bytes, pitch), bytes).CopyTo(linear.AsSpan((y * across + x) * bytes));
        return linear;
    }

    private static int Micro(int x, int y, int bytes, int pitch) => 64 * bytes * (x / 8 + y / 8 * (pitch / 8)) + bytes * Within(x, y, bytes);

    private static int Macro(int x, int y, int bytes, int pitch, int swizzle)
    {
        // Two pipes and four banks, in tiles of 32 x 16.
        var pipe = (y >> 3 ^ x >> 3) & 1;
        var bank = (y / 32 ^ x >> 3) & 1 | 2 * ((y / 16 ^ x >> 4) & 1);
        var both = (pipe + 2 * bank ^ swizzle) & 7;
        var total = bytes * Within(x, y, bytes) + (x / 32 + pitch / 32 * (y / 16)) * (32 * 16 * bytes) / 8;
        return both >> 1 << 9 | (both & 1) << 8 | total & 0xFF | (total & ~0xFF) << 3;
    }

    private static int Within(int x, int y, int bytes)
    {
        int x0 = x & 1, x1 = x >> 1 & 1, x2 = x >> 2 & 1, y0 = y & 1, y1 = y >> 1 & 1, y2 = y >> 2 & 1;
        return bytes switch
        {
            4 => x0 | x1 << 1 | y0 << 2 | x2 << 3 | y1 << 4 | y2 << 5,
            8 => x0 | y0 << 1 | x1 << 2 | x2 << 3 | y1 << 4 | y2 << 5,
            _ => y0 | x0 << 1 | x1 << 2 | x2 << 3 | y1 << 4 | y2 << 5,
        };
    }

    // ------------------------------------------------------------ the blocks

    private static void Block(ReadOnlySpan<byte> from, int kind, Span<int> colors)
    {
        Span<byte> one = stackalloc byte[16], two = stackalloc byte[16];
        if (kind == 5)
        {
            // Brightness and alpha.
            Ramp(from, one);
            Ramp(from[8..], two);
            for (var i = 0; i < 16; i++) colors[i] = two[i] << 24 | one[i] * 0x010101;
            return;
        }
        var color = kind == 1 ? from : from[8..];
        int c0 = BinaryPrimitives.ReadUInt16LittleEndian(color), c1 = BinaryPrimitives.ReadUInt16LittleEndian(color[2..]);
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(color[4..]);
        Span<int> palette = [Rgb(c0), Rgb(c1), 0, 0];
        if (kind != 1 || c0 > c1)
        {
            palette[2] = Mix(palette[0], palette[1], 2, 1);
            palette[3] = Mix(palette[0], palette[1], 1, 2);
        }
        else palette[2] = Mix(palette[0], palette[1], 1, 1);
        for (var i = 0; i < 16; i++) colors[i] = palette[(int)(bits >> 2 * i & 3)];
        if (kind == 3) Ramp(from, one);
        else if (kind == 2) for (var i = 0; i < 16; i++) one[i] = (byte)((from[i / 2] >> i % 2 * 4 & 15) * 17);
        if (kind != 1) for (var i = 0; i < 16; i++) colors[i] = colors[i] & 0xFFFFFF | one[i] << 24;
    }

    private static int Rgb(int c) => unchecked((int)0xFF000000) | (c >> 11) * 255 / 31 << 16 | (c >> 5 & 63) * 255 / 63 << 8 | (c & 31) * 255 / 31;

    private static int Mix(int a, int b, int wa, int wb)
    {
        var mixed = unchecked((int)0xFF000000);
        for (var shift = 0; shift < 24; shift += 8) mixed |= ((a >> shift & 255) * wa + (b >> shift & 255) * wb) / (wa + wb) << shift;
        return mixed;
    }

    private static void Ramp(ReadOnlySpan<byte> from, Span<byte> values)
    {
        int a = from[0], b = from[1];
        ulong bits = 0;
        for (var i = 0; i < 6; i++) bits |= (ulong)from[2 + i] << 8 * i;
        for (var i = 0; i < 16; i++)
        {
            var k = (int)(bits >> 3 * i & 7);
            values[i] = (byte)(k == 0 ? a : k == 1 ? b : a > b ? ((8 - k) * a + (k - 1) * b) / 7 : k == 6 ? 0 : k == 7 ? 255 : ((6 - k) * a + (k - 1) * b) / 5);
        }
    }
}
