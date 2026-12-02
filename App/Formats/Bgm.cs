using System.Buffers.Binary;
using System.Globalization;

namespace WiiUUnityTools;

/// <summary>Music of a manual: 16-bit samples of each channel.</summary>
/// <param name="Loop">Where it goes on after the end, in frames; null when it's played once.</param>
internal sealed record Music(short[][] Channels, int Rate, int? Loop)
{
    public int Frames => Channels[0].Length;
    public double Seconds => Frames / (double)Rate;

    /// <summary>Left and right in turn.</summary>
    public short[] Interleaved()
    {
        var samples = new short[Frames * 2];
        for (var i = 0; i < Frames; i++)
        {
            samples[2 * i] = Channels[0][i];
            samples[2 * i + 1] = Channels[^1][i];
        }
        return samples;
    }
}

/// <summary>
/// bgm.sqsa, the music that plays while an XHTML manual is open: a header, and a sound archive (BFSAR) with one
/// wave sound, BGM_DEFAULT. Its wave (FWAV) is DSP-ADPCM and the last thing in the file.
/// </summary>
internal static class Bgm
{
    public const int Rate = 32000;
    /// <summary>
    /// The longest that is used. 140 s (5.12 MB) plays, while 170 s (6.22 MB) and more stays silent without an
    /// error; the limit is likely 5 MiB (143 s). The largest retail one is 4.07 MB.
    /// </summary>
    public const int MostSeconds = 140;
    public static long MostSize => Size(MostSeconds * Rate);
    private const int FwavOffset = 0x5A0;

    // Super Mario Maker's, but with the sound's volume (7f) of Paper Mario: Color Splash.
    // The parts of the archive that don't depend on the wave, as 32-bit words from 0x40 on; "n*" is n zeros.
    private const string Archive =
        "46534152 feff0040 20200 0 30000 20000000 40 120 20010000 160 1e0 20020000 340 3* 53545247 120 24000000 10 24010000 74 4 1f010000 34 c 1f010000 40 b " +
        "1f010000 4b e 1f010000 59 b 42474d5f 44454641 554c5400 57534453 45545f42 474d0047 524f5550 5f444546 41554c54 504c41 5945525f 42474d00 2 7 1ffff " +
        "ffffffff ffffffff 0 1000000 1ffff ffffffff ffffffff 1 2000000 3 6 4 ffffffff ffffffff 1ffff ffffffff ffffffff 3 4000000 5 3 1 ffffffff ffffffff 1ffff " +
        "ffffffff ffffffff 2 6000000 5 0 5 ffffffff ffffffff 4* 494e464f 1e0 21000000 40 21040000 a0 21010000 e4 21030000 e8 21050000 100 21020000 118 21060000 " +
        "134 220b0000 1bc 1 22000000 c 0 4000000 7f000000 22020000 44 80020107 2* 40 30 0 0 f 3f000000 1000000 3* 1 1 40 1 22040000 c 1000000 1000000 " +
        "1000000 20 22050000 28 1 1 1 0 1000000 c 3* 1 22070000 c 2 2* 1 22080000 c 1 1 2 1 22090000 c 2 3 3 0 3 220a0000 1c 220a0000 40 220a0000 64 220c0000 c " +
        "0 1f000000 18 dc 1000000 14 0 220c0000 c 2* f8 8c 1000000 14 0 220c0000 c 0 1f000000 198 0 1000000 14 2* 40004 80010 100100 3* 46494c45 7* 46575344 " +
        "feff0020 10100 dc 10000 68000000 20 bc 494e464f bc 1000000 10 1010000 1c 1 5000000 0 1 49000000 c 49010000 18 1010000 48 1010000 78 307 40 3f800000 40 " +
        "18 20 7f030000 2* 8 7f7f7f7f 7f000000 1 49030000 c 0 8 1 49040000 c 4* 1 49020000 c 3* 46475250 feff0040 10000 a0 30000 78000000 40 20 78010000 60 20 " +
        "78020000 80 20 2* 494e464f 20 6* 46494c45 20 6* 494e4658 20 6* 46574152 feff0040 10000 0 20000 68000000 40 20 68010000 60 6* 494e464f 20 1 1f000000 18 " +
        "3*";

    // ------------------------------------------------------------ the file

    /// <exception cref="InvalidDataException">It isn't one.</exception>
    public static Music Read(byte[] file)
    {
        try
        {
            int U(int at) => BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            if (!file.AsSpan(0, 4).SequenceEqual("SqSa"u8)) throw new InvalidDataException("This isn't a manual's bgm.sqsa.");
            var archive = U(0x18);
            var found = file.AsSpan(archive).IndexOf("FWAR"u8);
            if (found < 0) throw new InvalidDataException("This bgm.sqsa has no wave archive.");
            var waves = archive + found;
            if (file.AsSpan(waves + 4).IndexOf("FWAR"u8) >= 0) throw new InvalidDataException("This bgm.sqsa has more than one wave archive, which this app doesn't know.");
            var info = waves + U(waves + 0x18);
            if (U(info + 8) != 1) throw new InvalidDataException("This bgm.sqsa has more than one wave, which this app doesn't know.");
            return ReadWave(file.AsSpan(waves + U(waves + 0x24) + 8 + U(info + 0x10), U(info + 0x14)).ToArray());
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException("The bgm.sqsa is damaged.", e); }
    }

    private static Music ReadWave(byte[] wave)
    {
        int U(int at) => BinaryPrimitives.ReadInt32BigEndian(wave.AsSpan(at));
        int info = U(0x18) + 8, data = U(0x24) + 8;
        if (wave[info] != 2) throw new InvalidDataException("The music isn't DSP-ADPCM, which this app doesn't know.");
        int rate = U(info + 4), loop = U(info + 8), frames = U(info + 12), table = info + 20, channels = U(table);
        if (channels is < 1 or > 8 || rate is < 1000 or > 96000 || frames is < 1 or > 100_000_000) throw new InvalidDataException("The bgm.sqsa is damaged.");
        // Each 14 samples of a channel take 8 bytes: more than the file can hold means it's damaged, not a huge allocation.
        if ((frames + 13L) / 14 * 8 > wave.Length) throw new InvalidDataException("The bgm.sqsa is damaged.");
        var read = new short[channels][];
        for (var c = 0; c < channels; c++)
        {
            var at = table + U(table + 8 + c * 8);
            var coefficients = new int[16];
            for (var i = 0; i < 16; i++) coefficients[i] = BinaryPrimitives.ReadInt16BigEndian(wave.AsSpan(at + U(at + 12) + 2 * i));
            read[c] = Adpcm.Decode(wave.AsSpan(data + U(at + 4)), coefficients, frames);
        }
        return new Music(read, rate, wave[info + 1] != 0 ? loop : null);
    }

    public static byte[] Write(Music music, CancellationToken cancel) => Pack(WriteWave(music, cancel));

    internal static byte[] Pack(byte[] wave)
    {
        var bytes = new BigEndian().Text("SqSa").U32(0).U32(0x40).U32(1).U32(1).U32(0).U32(0x40).U32(0).U32(0x01000000).PadTo(0x40);
        foreach (var word in Archive.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word[^1] == '*') for (var n = int.Parse(word[..^1], CultureInfo.InvariantCulture); n > 0; n--) bytes.U32(0);
            else bytes.U32(uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
        if (bytes.Length != 0x580) throw new InvalidOperationException($"The archive's parts are {bytes.Length:x} bytes.");
        bytes.Text("FILE").U32((uint)(0x20 + wave.Length)).PadTo(FwavOffset).Bytes(wave);
        var end = bytes.Length;
        bytes.PadTo((end + 0x3F) & ~0x3F);
        var file = bytes.ToArray();
        void Set(int at, int value) => BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(at), value);
        const int waves = 0x520;
        Set(0x04, file.Length);
        Set(0x1C, end - 0x40);
        Set(0x4C, end - 0x40);
        Set(0x74, end - 0x380);      // the FILE block, in the list and itself
        Set(0x384, end - 0x380);
        Set(0x354, end - waves);     // the wave archive, in the list of files and itself
        Set(0x52C, end - waves);
        Set(0x548, end - 0x580);
        Set(0x574, wave.Length);
        return file;
    }

    private static byte[] WriteWave(Music music, CancellationToken cancel)
    {
        var count = music.Channels.Length;
        // A frame of the coding is 14 samples, and a loop begins at one.
        var loop = music.Loop is { } l ? l / 14 * 14 : 0;
        var coded = new Adpcm.Coded[count];
        Parallel.For(0, count, new ParallelOptions { CancellationToken = cancel }, c => coded[c] = Adpcm.Encode(music.Channels[c], loop, cancel));
        var stride = (coded[0].Data.Length + 0x1F) & ~0x1F;
        int table = 4 + 8 * count, adpcm = table + 20 * count;
        var info = new BigEndian().Text("INFO").U32(0).Bytes([2, (byte)(music.Loop is null ? 0 : 1), 0, 0]).U32((uint)music.Rate).U32((uint)loop).U32((uint)music.Frames).U32((uint)loop).U32((uint)count);
        for (var c = 0; c < count; c++) info.U32(0x71000000).U32((uint)(table + 20 * c));
        for (var c = 0; c < count; c++) info.U32(0x1F000000).U32((uint)(0x18 + stride * c)).U32(0x03000000).U32((uint)(adpcm + 46 * c - (table + 20 * c))).U32(0);
        foreach (var channel in coded)
        {
            foreach (var value in channel.Coefficients) info.U16((ushort)(short)value);
            info.U16(channel.Data[0]).U16(0).U16(0);
            // What the decoder has to know at the loop.
            info.U16(music.Loop is null ? 0 : channel.Data[loop / 14 * 8]).U16(music.Loop is null ? 0 : (ushort)channel.Before1).U16(music.Loop is null ? 0 : (ushort)channel.Before2).U16(0);
        }
        info.PadTo((info.Length + 0x1F) & ~0x1F);
        var infoBytes = info.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(infoBytes.AsSpan(4), infoBytes.Length);
        var data = new BigEndian().Text("DATA").U32(0).PadTo(0x20);
        for (var c = 0; c < count; c++)
        {
            data.Bytes(coded[c].Data);
            if (c < count - 1) data.PadTo(0x20 + stride * (c + 1));
        }
        var dataBytes = data.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(dataBytes.AsSpan(4), dataBytes.Length);
        return new BigEndian().Text("FWAV").U32(0xFEFF0040).U32(0x00010200).U32((uint)(0x40 + infoBytes.Length + dataBytes.Length)).U32(0x00020000)
            .U32(0x70000000).U32(0x40).U32((uint)infoBytes.Length).U32(0x70010000).U32((uint)(0x40 + infoBytes.Length)).U32((uint)dataBytes.Length).PadTo(0x40).Bytes(infoBytes).Bytes(dataBytes).ToArray();
    }

    /// <summary>How large the file gets.</summary>
    public static long Size(int frames) => FwavOffset + 0x100 + 2L * ((frames + 13) / 14 * 8 + 0x20);
}

/// <summary>Nintendo's 4-bit coding of sounds. Each 14 samples choose one of 8 predictors.</summary>
internal static class Adpcm
{
    /// <param name="Before1">The decoded sample before the loop, and the one before that.</param>
    public sealed record Coded(int[] Coefficients, byte[] Data, short Before1, short Before2);

    public static short[] Decode(ReadOnlySpan<byte> data, int[] coefficients, int count)
    {
        var samples = new short[count];
        int one = 0, two = 0, at = 0;
        for (var n = 0; n < count; at += 8)
        {
            int scale = 1 << (data[at] & 15), c1 = coefficients[(data[at] >> 4 & 7) * 2], c2 = coefficients[(data[at] >> 4 & 7) * 2 + 1];
            for (var i = 0; i < 14 && n < count; i++, n++)
            {
                var value = i % 2 == 0 ? data[at + 1 + i / 2] >> 4 : data[at + 1 + i / 2] & 15;
                if (value >= 8) value -= 16;
                var sample = Math.Clamp(((value * scale << 11) + 1024 + c1 * one + c2 * two) >> 11, -32768, 32767);
                samples[n] = (short)sample;
                (two, one) = (one, sample);
            }
        }
        return samples;
    }

    public static Coded Encode(short[] samples, int loop, CancellationToken cancel)
    {
        var coefficients = Refine(samples, First(samples), cancel);
        var data = new byte[(samples.Length + 13) / 14 * 8];
        short before1 = 0, before2 = 0;
        int one = 0, two = 0;
        Span<int> frame = stackalloc int[14];
        Span<int> nibbles = stackalloc int[14];
        Span<int> best = stackalloc int[14];
        for (var f = 0; f * 14 < samples.Length; f++)
        {
            if (f % 4096 == 0) cancel.ThrowIfCancellationRequested();
            if (f * 14 == loop) (before1, before2) = ((short)one, (short)two);
            for (var i = 0; i < 14; i++) frame[i] = f * 14 + i < samples.Length ? samples[f * 14 + i] : 0;
            long least = long.MaxValue;
            int header = 0, last1 = 0, last2 = 0;
            for (var k = 0; k < 8; k++)
            {
                int c1 = coefficients[2 * k], c2 = coefficients[2 * k + 1], p1 = one, p2 = two, peak = 0;
                foreach (var v in frame)
                {
                    peak = Math.Max(peak, Math.Abs(v - ((c1 * p1 + c2 * p2 + 1024) >> 11)));
                    (p2, p1) = (p1, v);
                }
                var s = 0;
                while (s < 12 && peak > 7 << s) s++;
                // The scale that the peak asks for, and its neighbors.
                for (var scale = Math.Max(0, s - 1); scale <= Math.Min(12, s + 1); scale++)
                {
                    long error = 0;
                    (p1, p2) = (one, two);
                    for (var i = 0; i < 14 && error < least; i++)
                    {
                        var predicted = c1 * p1 + c2 * p2 + 1024;
                        var q = (int)Math.Clamp(Math.Round(((double)(frame[i] << 11) - predicted) / (1 << scale + 11), MidpointRounding.AwayFromZero), -8, 7);
                        var y = Math.Clamp(((q * (1 << scale) << 11) + predicted) >> 11, -32768, 32767);
                        error += (long)(frame[i] - y) * (frame[i] - y);
                        nibbles[i] = q & 15;
                        (p2, p1) = (p1, y);
                    }
                    if (error >= least) continue;
                    (least, header, last1, last2) = (error, k << 4 | scale, p1, p2);
                    nibbles.CopyTo(best);
                }
            }
            data[f * 8] = (byte)header;
            for (var i = 0; i < 7; i++) data[f * 8 + 1 + i] = (byte)(best[2 * i] << 4 | best[2 * i + 1]);
            (one, two) = (last1, last2);
        }
        return new Coded(coefficients, data, before1, before2);
    }

    // Second-order prediction of short parts, in eight groups.
    private static (double, double)[] First(short[] x)
    {
        const int window = 256;
        var points = new List<(double A1, double A2, double Weight)>();
        for (var start = 0; start < x.Length - window; start += window)
        {
            double r0 = 0, r1 = 0, r2 = 0;
            for (var i = start + 2; i < start + window; i++)
            {
                double v = x[i];
                r0 += v * v;
                r1 += v * x[i - 1];
                r2 += v * x[i - 2];
            }
            var det = r0 * r0 - r1 * r1;
            if (r0 < 1e3 || Math.Abs(det) < 1e-6) continue;
            points.Add((Math.Clamp((r1 * r0 - r1 * r2) / det, -3.99, 3.99), Math.Clamp((r2 * r0 - r1 * r1) / det, -3.99, 3.99), Math.Sqrt(r0)));
        }
        if (points.Count < 8) points.AddRange([(0, 0, 1), (1, 0, 1), (2, -1, 1), (1.5, -0.6, 1), (1.8, -0.85, 1), (0.9, 0, 1), (1.2, -0.3, 1), (1.95, -0.97, 1)]);
        points.Sort();
        var centers = new (double A1, double A2)[8];
        for (var k = 0; k < 8; k++) centers[k] = (points[(int)((k + 0.5) * points.Count / 8)].A1, points[(int)((k + 0.5) * points.Count / 8)].A2);
        for (var round = 0; round < 20; round++)
        {
            var sums = new (double A1, double A2, double Weight)[8];
            foreach (var p in points)
            {
                var near = 0;
                for (var k = 1; k < 8; k++) if (Distance(centers[k], p) < Distance(centers[near], p)) near = k;
                sums[near] = (sums[near].A1 + p.A1 * p.Weight, sums[near].A2 + p.A2 * p.Weight, sums[near].Weight + p.Weight);
            }
            for (var k = 0; k < 8; k++) if (sums[k].Weight > 0) centers[k] = (sums[k].A1 / sums[k].Weight, sums[k].A2 / sums[k].Weight);
        }
        return centers;

        static double Distance((double A1, double A2) c, (double A1, double A2, double) p) => (c.A1 - p.A1) * (c.A1 - p.A1) + (c.A2 - p.A2) * (c.A2 - p.A2);
    }

    // Each frame goes to the pair that predicts it best, then each pair is solved again from its frames.
    private static int[] Refine(short[] x, (double A1, double A2)[] pairs, CancellationToken cancel)
    {
        var frames = new List<(double E, double C0, double C1, double R00, double R01, double R11)>();
        for (var f = 2; f < x.Length - 14; f += 14)
        {
            double e = 0, c0 = 0, c1 = 0, r00 = 0, r01 = 0, r11 = 0;
            for (var n = f; n < f + 14; n++)
            {
                double v = x[n], p1 = x[n - 1], p2 = x[n - 2];
                e += v * v;
                c0 += v * p1;
                c1 += v * p2;
                r00 += p1 * p1;
                r01 += p1 * p2;
                r11 += p2 * p2;
            }
            if (e > 0) frames.Add((e, c0, c1, r00, r01, r11));
        }
        for (var round = 0; round < 12; round++)
        {
            cancel.ThrowIfCancellationRequested();
            var sums = new (double C0, double C1, double R00, double R01, double R11)[8];
            foreach (var s in frames)
            {
                var (least, best) = (double.MaxValue, 0);
                for (var k = 0; k < 8; k++)
                {
                    var (a1, a2) = pairs[k];
                    var error = s.E - 2 * a1 * s.C0 - 2 * a2 * s.C1 + a1 * a1 * s.R00 + 2 * a1 * a2 * s.R01 + a2 * a2 * s.R11;
                    if (error < least) (least, best) = (error, k);
                }
                ref var a = ref sums[best];
                a = (a.C0 + s.C0, a.C1 + s.C1, a.R00 + s.R00, a.R01 + s.R01, a.R11 + s.R11);
            }
            for (var k = 0; k < 8; k++)
            {
                var a = sums[k];
                var det = a.R00 * a.R11 - a.R01 * a.R01;
                if (det > 1e-9) pairs[k] = (Math.Clamp((a.C0 * a.R11 - a.C1 * a.R01) / det, -7.9, 7.9), Math.Clamp((a.C1 * a.R00 - a.C0 * a.R01) / det, -7.9, 7.9));
            }
        }
        return [.. pairs.SelectMany(p => new[] { (int)Math.Round(p.A1 * 2048), (int)Math.Round(p.A2 * 2048) })];
    }
}
