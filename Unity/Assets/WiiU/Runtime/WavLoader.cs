using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

// Minimal RIFF/WAVE reader for runtime loading (PCM 8/16/24/32-bit and 32-bit float).
// WAV is little-endian and the Wii U CPU is big-endian, so all reads are done byte-wise
// instead of through BitConverter (which uses the host byte order).
//
// The file is read in small chunks straight into the clip (AudioClip.SetData at an offset): reading it whole
// (File.ReadAllBytes + one float[] for every sample) would make ~135 MB of managed arrays per song, which the Wii U's
// GC heap never gives back, so a few songs would run it out of memory. Only the clip itself is big.
// A whole song isn't loaded this way: its clip alone is ~85 MB of native memory for 4 minutes, too big for the Wii U;
// WavStream plays it from the file.
public static class WavLoader
{
    const int ChunkFrames = 16384;

    // Reused between loads (main thread only): one chunk of file bytes, its samples, and a second file's for mixing.
    static byte[] chunkBytes = new byte[0];
    static float[] chunkSamples = new float[0];
    static float[] mixSamples = new float[0];
    static readonly byte[] header = new byte[64];

    internal class Wav
    {
        public string name;
        public Stream stream;   // SdFileStream: Mono's FileStream crashes when the SD card is taken out mid-read
        public int format, channels, rate, bits, blockAlign;
        public long dataOffset;
        public int frames;
    }

    public static AudioClip Load(string path)
    {
        return Load(new[] { path }, 0f, -1f);
    }

    // A slice of the files, mixed sample by sample (a backing track and its vocals, say). The files must
    // match in channels and rate; one that doesn't is left out (warned). lengthSeconds < 0 = to the end.
    // A slice past the end is moved back so it still ends on the song's last frame.
    public static AudioClip Load(string[] paths, float startSeconds, float lengthSeconds)
    {
        if (paths == null || paths.Length == 0) throw new ArgumentException("WavLoader: no files to load");
        Wav[] wavs = new Wav[paths.Length];
        AudioClip clip = null;
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                wavs[i] = Open(paths[i]);
                if (i > 0 && (wavs[i].channels != wavs[0].channels || wavs[i].rate != wavs[0].rate))
                {
                    Debug.LogWarning("WavLoader: " + wavs[i].name + " is " + wavs[i].channels + " ch " + wavs[i].rate
                                     + " Hz, " + wavs[0].name + " is " + wavs[0].channels + " ch " + wavs[0].rate + " Hz: left out of the mix.");
                    wavs[i].stream.Dispose();
                    wavs[i] = null;
                }
            }

            Wav first = wavs[0];
            int channels = first.channels;
            int total = first.frames;
            for (int i = 1; i < wavs.Length; i++)
                if (wavs[i] != null) total = Math.Min(total, wavs[i].frames);

            int start = Mathf.Clamp(Mathf.RoundToInt(startSeconds * first.rate), 0, total);
            int count = lengthSeconds < 0f ? total - start : Math.Min(Mathf.RoundToInt(lengthSeconds * first.rate), total);
            if (start + count > total) start = total - count;
            if (count <= 0)
                throw new FormatException(first.name + ": no audio data");

            clip = AudioClip.Create(first.name, count, channels, first.rate, false);
            for (int i = 0; i < wavs.Length; i++)
                if (wavs[i] != null) wavs[i].stream.Seek(wavs[i].dataOffset + (long)start * wavs[i].blockAlign, SeekOrigin.Begin);

            int done = 0;
            while (done < count)
            {
                int frames = Math.Min(ChunkFrames, count - done);
                int samples = frames * channels;
                // SetData writes the whole array, so the last (shorter) chunk gets arrays of its own size.
                float[] target = frames == ChunkFrames ? Buffer(ref chunkSamples, samples) : new float[samples];
                ReadSamples(first, frames, target);
                for (int i = 1; i < wavs.Length; i++)
                {
                    if (wavs[i] == null) continue;
                    float[] other = frames == ChunkFrames ? Buffer(ref mixSamples, samples) : new float[samples];
                    ReadSamples(wavs[i], frames, other);
                    for (int s = 0; s < samples; s++) target[s] += other[s];
                }
                clip.SetData(target, done);
                done += frames;
            }
            return clip;
        }
        catch
        {
            if (clip != null) UnityEngine.Object.Destroy(clip);   // a read failed part way: don't leak the half-filled clip
            throw;
        }
        finally
        {
            for (int i = 0; i < wavs.Length; i++)
                if (wavs[i] != null) wavs[i].stream.Dispose();
        }
    }

    static float[] Buffer(ref float[] buffer, int length)
    {
        if (buffer.Length != length) buffer = new float[length];
        return buffer;
    }

    // Reads the header and leaves the stream at the data chunk's start.
    internal static Wav Open(string path)
    {
        Wav wav = new Wav();
        wav.name = Path.GetFileNameWithoutExtension(path);
        wav.stream = SdFileStream.OpenRead(path);
        try
        {
            Stream fs = wav.stream;
            if (ReadFully(fs, header, 12) < 12 || Ascii(header, 0) != "RIFF" || Ascii(header, 8) != "WAVE")
                throw new FormatException(wav.name + ": not a RIFF/WAVE file");

            int dataSize = -1;
            while (ReadFully(fs, header, 8) == 8)
            {
                string id = Ascii(header, 0);
                long size = (uint)S32(header, 4);   // unsigned: a streamed WAV's data chunk may say 0xFFFFFFFF
                long next = fs.Position + size + (size & 1);

                if (id == "fmt ")
                {
                    int n = ReadFully(fs, header, (int)Math.Min(size, header.Length));
                    if (n < 16) break;
                    wav.format = U16(header, 0);
                    wav.channels = U16(header, 2);
                    wav.rate = S32(header, 4);
                    wav.blockAlign = U16(header, 12);
                    wav.bits = U16(header, 14);
                    // WAVE_FORMAT_EXTENSIBLE: real format is the first 2 bytes of the sub-format GUID
                    if (wav.format == 0xFFFE && n >= 26)
                        wav.format = U16(header, 24);
                }
                else if (id == "data")
                {
                    wav.dataOffset = fs.Position;
                    dataSize = (int)Math.Min(Math.Min(size, fs.Length - fs.Position), int.MaxValue);
                    break;
                }
                fs.Seek(next, SeekOrigin.Begin);
            }

            if (dataSize < 0 || wav.channels == 0)
                throw new FormatException(wav.name + ": missing fmt or data chunk");
            if (wav.format != 1 && wav.format != 3)
                throw new FormatException(wav.name + ": unsupported WAV format " + wav.format + " (only PCM and float)");
            if (wav.bits != 8 && wav.bits != 16 && wav.bits != 24 && wav.bits != 32)
                throw new FormatException(wav.name + ": unsupported bit depth " + wav.bits);
            if (wav.format == 3 && wav.bits != 32)
                throw new FormatException(wav.name + ": " + wav.bits + "-bit float (only 32-bit float)");
            // A block can be padded past channels x sample size, never shorter: a smaller value is a broken header.
            if (wav.blockAlign < wav.channels * wav.bits / 8) wav.blockAlign = wav.channels * wav.bits / 8;
            wav.frames = dataSize / wav.blockAlign;
            return wav;
        }
        catch
        {
            wav.stream.Dispose();
            throw;
        }
    }

    static void ReadSamples(Wav wav, int frames, float[] samples)
    {
        int bytes = frames * wav.blockAlign;
        if (chunkBytes.Length < bytes) chunkBytes = new byte[bytes];
        byte[] data = chunkBytes;
        int got = ReadFully(wav.stream, data, bytes);
        if (got < bytes) Array.Clear(data, got, bytes - got);   // a file cut short: silence
        Decode(wav, data, frames, samples);
    }

    // frames of the file's bytes to floats. Thread-safe (WavStream decodes on its reader thread).
    // Each frame starts at a multiple of blockAlign, which may be padded past channels x sample size.
    internal static void Decode(Wav wav, byte[] data, int frames, float[] samples)
    {
        int bytesPerSample = wav.bits / 8;
        int channels = wav.channels, blockAlign = wav.blockAlign;
        int format = wav.format, bits = wav.bits;
        for (int f = 0, i = 0; f < frames; f++)
        {
            int p = f * blockAlign;
            for (int c = 0; c < channels; c++, i++, p += bytesPerSample)
            {
                if (format == 3)
                    samples[i] = F32(data, p);
                else if (bits == 8)
                    samples[i] = (data[p] - 128) / 128f;
                else if (bits == 16)
                    samples[i] = (short)(data[p] | data[p + 1] << 8) / 32768f;
                else if (bits == 24)
                    samples[i] = ((data[p] << 8 | data[p + 1] << 16 | data[p + 2] << 24) >> 8) / 8388608f;
                else
                    samples[i] = S32(data, p) / 2147483648f;
            }
        }
    }

    internal static int ReadFully(Stream s, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buffer, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    static int U16(byte[] d, int p)
    {
        return d[p] | d[p + 1] << 8;
    }

    static int S32(byte[] d, int p)
    {
        return d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24;
    }

    // The int's bits as a float, in any host byte order, without a shared buffer.
    [StructLayout(LayoutKind.Explicit)]
    struct IntFloat
    {
        [FieldOffset(0)] public int i;
        [FieldOffset(0)] public float f;
    }

    static float F32(byte[] d, int p)
    {
        IntFloat u = new IntFloat();
        u.i = S32(d, p);
        return u.f;
    }

    static string Ascii(byte[] data, int offset)
    {
        return System.Text.Encoding.ASCII.GetString(data, offset, 4);
    }
}
