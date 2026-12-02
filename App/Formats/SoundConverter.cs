using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WiiUUnityTools;

/// <summary>Which part of a sound to use, in frames, and how.</summary>
internal sealed record SoundCut(int Start, int Frames, int Fade, double Volume, int Loop);

/// <summary>Reads, trims and converts sounds with ffmpeg, in a temporary folder of its own.</summary>
internal sealed class SoundConverter : IDisposable
{
    public const int MaxSeconds = 600;

    private readonly TempFolder temp = new();
    private string? source;

    internal string Folder => temp.Folder;

    /// <summary>Converts a whole sound (or a video's sound) to 48 kHz stereo. Later cuts are made from it.</summary>
    /// <exception cref="InvalidDataException">There is no sound that can be read.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public Sound Load(string path, CancellationToken cancel)
    {
        var wav = temp.NewFile(".wav");
        try
        {
            Sound sound;
            if (Path.GetExtension(path).Equals(".btsnd", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(path).Length > 200 << 20) throw new InvalidDataException("The file is too large.");
                sound = BootSound.Read(File.ReadAllBytes(path));
                File.WriteAllBytes(wav, BootSound.Wav(sound, repeat: false));
            }
            else
            {
                Ffmpeg.Run("sound", cancel, ["-i", Path.GetFullPath(path), "-vn", "-sn", "-dn", "-map", "0:a:0", "-t", MaxSeconds.ToString(CultureInfo.InvariantCulture), .. Output(wav)]);
                var samples = ReadWav(wav);
                var loop = LoopIn(path);
                sound = new Sound(samples, loop < samples.Length / 2 ? loop : 0);
            }
            cancel.ThrowIfCancellationRequested();
            if (source is not null) TempFolder.Delete(source);
            source = wav;
            return sound;
        }
        catch
        {
            TempFolder.Delete(wav);
            throw;
        }
    }

    /// <summary>Trims the loaded sound into a temporary file, and reads that.</summary>
    public Sound Cut(SoundCut cut, CancellationToken cancel) => new(Cut(cut, Sound.Rate, cancel), cut.Loop);

    /// <summary>The same for a manual's music, which can have another rate and need not loop.</summary>
    public Music CutMusic(SoundCut cut, int rate, bool loops, CancellationToken cancel)
    {
        var samples = Cut(cut, rate, cancel);
        short[] left = new short[samples.Length / 2], right = new short[left.Length];
        for (var i = 0; i < left.Length; i++) (left[i], right[i]) = (samples[2 * i], samples[2 * i + 1]);
        return new Music([left, right], rate, loops ? (int)Math.Min((long)cut.Loop * rate / Sound.Rate, left.Length - 1) : null);
    }

    private short[] Cut(SoundCut cut, int rate, CancellationToken cancel)
    {
        var from = source ?? throw new InvalidOperationException();
        var wav = temp.NewFile(".wav");
        try
        {
            // ffmpeg reads its numbers the same way whatever language Windows is set to.
            var filter = string.Create(CultureInfo.InvariantCulture, $"atrim=start_sample={cut.Start}:end_sample={cut.Start + cut.Frames},asetpts=PTS-STARTPTS");
            if (cut.Volume != 1) filter += string.Create(CultureInfo.InvariantCulture, $",volume={cut.Volume:0.####}");
            if (cut.Fade > 0) filter += string.Create(CultureInfo.InvariantCulture, $",afade=t=out:start_sample={cut.Frames - cut.Fade}:nb_samples={cut.Fade}");
            Ffmpeg.Run("sound", cancel, ["-i", from, "-af", filter, .. Output(wav, rate)]);
            return ReadWav(wav);
        }
        finally { TempFolder.Delete(wav); }
    }

    private static string[] Output(string wav, int rate = Sound.Rate) => ["-ac", "2", "-ar", rate.ToString(CultureInfo.InvariantCulture), "-c:a", "pcm_s16le", "-map_metadata", "-1", "-bitexact", "-f", "wav", wav];

    private static short[] ReadWav(string file)
    {
        var data = File.ReadAllBytes(file);
        foreach (var (name, at, size) in Chunks(data))
            if (name == "data" && size >= 4) return MemoryMarshal.Cast<byte, short>(data.AsSpan(at, size / 4 * 4)).ToArray();
        throw new InvalidDataException("There is no sound in this file.");
    }

    // A WAV can say where its loop starts. ffmpeg doesn't pass that on.
    private static int LoopIn(string path)
    {
        if (!Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) || new FileInfo(path).Length > 200 << 20) return 0;
        var data = File.ReadAllBytes(path);
        int rate = 0, loop = 0;
        foreach (var (name, at, size) in Chunks(data))
        {
            if (name == "fmt " && size >= 16) rate = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 4));
            if (name == "smpl" && size >= 60 && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 28)) > 0) loop = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 44));
        }
        return rate > 0 && loop > 0 ? (int)Math.Min((long)loop * Sound.Rate / rate, int.MaxValue) : 0;
    }

    private static List<(string Name, int At, int Size)> Chunks(byte[] data)
    {
        var chunks = new List<(string, int, int)>();
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8)) return chunks;
        for (long at = 12; at + 8 <= data.Length;)
        {
            long size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at + 4));
            chunks.Add((System.Text.Encoding.ASCII.GetString(data, (int)at, 4), (int)at + 8, (int)Math.Min(size, data.Length - at - 8)));
            at += 8 + size + (size & 1);
        }
        return chunks;
    }

    public void Dispose() => temp.Dispose();
}
