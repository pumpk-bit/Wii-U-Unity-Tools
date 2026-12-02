using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>Reads the true-color TGA pictures of a title's meta folder (24 or 32 bits, plain or RLE).</summary>
internal static class Tga
{
    public static (Bitmap Image, int Bits) Read(byte[] data)
    {
        if (data.Length < 18) throw new InvalidDataException("Not a TGA picture: too short");
        int type = data[2], bits = data[16], descriptor = data[17];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)), height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
        if (data[1] != 0 || type is not (2 or 10) || bits is not (24 or 32) || (descriptor & 0x10) != 0)
            throw new InvalidDataException("Not a 24 or 32-bit TGA picture");
        if (width is 0 or > 4096 || height is 0 or > 4096) throw new InvalidDataException($"Unsupported size: {width}×{height}");

        var step = bits / 8;
        var alpha = bits == 32 && (descriptor & 0x0F) == 8;
        var pixels = new int[width * height];
        var at = 18 + data[0];
        int Pixel(int offset)
        {
            if (offset + step > data.Length) throw new InvalidDataException("The picture is cut off");
            var a = alpha ? data[offset + 3] : 255;
            return a << 24 | data[offset + 2] << 16 | data[offset + 1] << 8 | data[offset];
        }

        for (var i = 0; i < pixels.Length;)
        {
            if (type == 2)
            {
                pixels[i++] = Pixel(at);
                at += step;
                continue;
            }
            if (at >= data.Length) throw new InvalidDataException("The picture is cut off");
            var packet = data[at++];
            var count = Math.Min((packet & 0x7F) + 1, pixels.Length - i);
            for (var n = 0; n < count; n++)
            {
                pixels[i++] = Pixel(at);
                if ((packet & 0x80) == 0) at += step;
            }
            if ((packet & 0x80) != 0) at += step;
        }

        var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var locked = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (var y = 0; y < height; y++)
        {
            // Rows go from the bottom up unless bit 5 says otherwise.
            var row = (descriptor & 0x20) != 0 ? y : height - 1 - y;
            Marshal.Copy(pixels, row * width, locked.Scan0 + y * locked.Stride, width);
        }
        image.UnlockBits(locked);
        return (image, bits);
    }

    /// <summary>The kind the SDK's own ones are: plain, from the bottom up, with a TGA 2.0 footer.</summary>
    public static byte[] Write(Bitmap picture, bool alpha)
    {
        int width = picture.Width, height = picture.Height, step = alpha ? 4 : 3;
        var data = new byte[18 + width * height * step + 26];
        data[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), (ushort)height);
        data[16] = (byte)(step * 8);
        data[17] = (byte)(alpha ? 8 : 0);
        var locked = picture.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var row = new byte[width * 4];
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(locked.Scan0 + (height - 1 - y) * locked.Stride, row, 0, row.Length);
            for (var x = 0; x < width; x++) row.AsSpan(x * 4, step).CopyTo(data.AsSpan(18 + (y * width + x) * step));
        }
        picture.UnlockBits(locked);
        "TRUEVISION-XFILE.\0"u8.CopyTo(data.AsSpan(data.Length - 18));
        return data;
    }
}
