using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>48 kHz stereo sound (left and right in turn), with the point a loop starts at.</summary>
internal sealed record Sound(short[] Samples, int Loop)
{
    public const int Rate = BootSound.Rate;
    public int Frames => Samples.Length / 2;
    public double Seconds => Frames / (double)Rate;
}

/// <summary>A title's bootSound.btsnd: two big-endian numbers (2, and the loop start in samples), then big-endian sound.</summary>
internal static class BootSound
{
    /// <summary>The SDK's sample rate and longest length for bootSound.btsnd.</summary>
    public const int Rate = 48000, MaxSeconds = 20;
    public const int MaxFrames = MaxSeconds * Rate;

    /// <exception cref="InvalidDataException">Not a boot sound.</exception>
    public static Sound Read(byte[] data)
    {
        if (data.Length < 12 || (data.Length - 8) % 4 != 0) throw new InvalidDataException("This isn't a boot sound: the length is wrong.");
        if (BinaryPrimitives.ReadUInt32BigEndian(data) > 2) throw new InvalidDataException("This isn't a boot sound: it starts differently.");
        var samples = new short[(data.Length - 8) / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(8 + i * 2));
        var loop = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));
        return new Sound(samples, loop < samples.Length / 2 ? (int)loop : 0);
    }

    public static byte[] Write(Sound sound)
    {
        var data = new byte[8 + sound.Samples.Length * 2];
        BinaryPrimitives.WriteUInt32BigEndian(data, 2);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)sound.Loop);
        for (var i = 0; i < sound.Samples.Length; i++) BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(8 + i * 2), sound.Samples[i]);
        return data;
    }

    /// <summary>A WAV file. With repeat, the looped part comes once more, to hear how it goes on.</summary>
    /// <param name="from">The frame it starts at.</param>
    public static byte[] Wav(Sound sound, bool repeat, int rate = Sound.Rate, int from = 0)
    {
        var sounds = MemoryMarshal.AsBytes(sound.Samples.AsSpan(Math.Clamp(from, 0, sound.Frames) * 2));
        var again = repeat ? MemoryMarshal.AsBytes(sound.Samples.AsSpan(sound.Loop * 2)) : [];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + sounds.Length + again.Length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(rate);
        writer.Write(rate * 4);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(sounds.Length + again.Length);
        writer.Write(sounds);
        writer.Write(again);
        writer.Flush();
        return stream.ToArray();
    }
}
