using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

// Loads a whole .m4a (AAC-LC or HE-AAC in an MP4, mono or stereo) into an AudioClip with the Wii U AAC decoder
// (SdAudio_* in SdCardPlugin.rpl, the same decoder SdVideoPlayer uses for a video's soundtrack).
// The decoder is single instance: don't load while an SdVideoPlayer with sound is open.
// Wii U only; in the editor use a .wav (WavLoader).
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public static class M4aLoader
{
#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("SdCardPlugin")] static extern int SdAudio_MemoryRequirement(int freqIndex, int channels, out int workSize);
    [DllImport("SdCardPlugin")] static extern int SdAudio_Open(IntPtr work, int workSize, IntPtr pcmMem, int freqIndex, int channels, int heAac, IntPtr firstFrame, int firstLength);
    [DllImport("SdCardPlugin")] static extern int SdAudio_Decode(IntPtr frame, int length, IntPtr output, int capacityFrames, out int outFreqIndex);
    [DllImport("SdCardPlugin")] static extern int SdAudio_End(IntPtr output, int capacityFrames, out int outFreqIndex);
    [DllImport("SdCardPlugin")] static extern void SdAudio_Close();
#endif

    const int Alignment = 256;
    const int AacMaxFrameSamples = 2048;                    // HE-AAC; AAC-LC is 1024
    const int AacPcmMemBytes = AacMaxFrameSamples * 2 * 6;  // matches SDAUDIO_PCM_MEM_BYTES in audio.cpp
    static readonly int[] AacRates = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000 };

    // Where the decoded frames go: an AudioClip (Load) or CafeAudioPlugin's memory (LoadToCafe).
    abstract class Target
    {
        public abstract void Begin(string name, int frames, int channels, int rate);
        // count samples of pcm (interleaved) from index `from`, to sample index `at` of the output.
        public abstract void Put(short[] pcm, int from, int count, int at);
        public abstract object Finish();
    }

    sealed class ClipTarget : Target
    {
        string name; int frames, channels, rate; float[] samples;
        public override void Begin(string n, int f, int c, int r) { name = n; frames = f; channels = c; rate = r; samples = new float[f * c]; }
        public override void Put(short[] pcm, int from, int count, int at)
        {
            for (int k = 0; k < count; k++) samples[at + k] = pcm[from + k] / 32768f;
        }
        public override object Finish()
        {
            AudioClip clip = AudioClip.Create(name, frames, channels, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }

    // Straight into the plugin's buffer as 16-bit (half a float clip's memory, and no AudioClip copy at all).
    sealed class CafeTarget : Target
    {
        readonly int track;
        IntPtr buffer;
        public int Frames, Channels, Rate;
        public CafeTarget(int track) { this.track = track; }
        public override void Begin(string n, int f, int c, int r)
        {
            Frames = f; Channels = c; Rate = r;
            buffer = CafeAudio.OpenMemory(track, f, c, r);
            if (buffer == IntPtr.Zero) throw new OutOfMemoryException(n + ": CafeAudioPlugin couldn't allocate " + (f * c * 2 / 1048576) + " MB");
        }
        public override void Put(short[] pcm, int from, int count, int at)
        {
            Marshal.Copy(pcm, from, new IntPtr(buffer.ToInt64() + (long)at * 2), count);
        }
        public override object Finish() { return null; }
    }

    public static AudioClip Load(string path)
    {
        return (AudioClip)Decode(path, new ClipTarget());
    }

    // The song decoded into CafeAudioPlugin's track (CafeAudio.OpenM4a). Its length and rate for the clock clip.
    internal static void LoadToCafe(string path, int track, out int frames, out int rate)
    {
        CafeTarget target = new CafeTarget(track);
        Decode(path, target);
        frames = target.Frames;
        rate = target.Rate;
    }

    static object Decode(string path, Target target)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        string name = Path.GetFileNameWithoutExtension(path);
        List<IntPtr> blocks = new List<IntPtr>();
        bool opened = false;
        try
        {
            using (Mp4Demuxer demux = new Mp4Demuxer(path))
            {
                Mp4Demuxer.Track audio = demux.FindTrack("soun");
                if (audio == null || audio.Codec != "mp4a" || audio.SampleCount < 2)
                    throw new FormatException(name + ": no AAC audio track");
                if (audio.AacObjectType != 2 && audio.AacObjectType != 5)
                    throw new FormatException(name + ": AAC object type " + audio.AacObjectType + " (only AAC-LC and HE-AAC)");
                if (audio.AacFreqIndex >= AacRates.Length)
                    throw new FormatException(name + ": AAC frequency index " + audio.AacFreqIndex);
                if (audio.AacChannels < 1 || audio.AacChannels > 2)
                    throw new FormatException(name + ": " + audio.AacChannels + " channels (only mono and stereo)");

                bool he = audio.AacObjectType == 5;
                int channels = audio.AacChannels;
                int frameSamples = he ? 2048 : 1024;
                int rate = AacRates[audio.AacFreqIndex] * (he ? 2 : 1);
                // The edit list start (encoder delay) is in track timescale units.
                int skip = (int)(audio.MediaStart * rate / Math.Max(1, audio.Timescale));
                int totalFrames = Math.Max(1, audio.SampleCount * frameSamples - skip);
                target.Begin(name, totalFrames, channels, rate);
                int total = totalFrames * channels;
                int written = 0;

                int workSize;
                int r = SdAudio_MemoryRequirement(audio.AacFreqIndex, channels, out workSize);
                if (r != 0) throw new Exception("SdAudio_MemoryRequirement failed " + r);
                IntPtr work = Alloc(blocks, workSize);
                IntPtr pcmMem = Alloc(blocks, AacPcmMemBytes);
                IntPtr frame = Alloc(blocks, Math.Max(audio.MaxSampleSize, 1600) + 64);
                IntPtr output = Alloc(blocks, AacMaxFrameSamples * channels * 2);
                short[] pcm = new short[AacMaxFrameSamples * channels];
                byte[] sample = null;   // reused for every frame
                int outFreq;

                // Frame 0 goes to SdAudio_Open; decoding starts at frame 1 (as in SdVideoPlayer).
                int length = demux.ReadSample(audio, 0, ref sample);
                Marshal.Copy(sample, 0, frame, length);
                r = SdAudio_Open(work, workSize, pcmMem, audio.AacFreqIndex, channels, he ? 1 : 0, frame, length);
                if (r != 0) throw new Exception("SdAudio_Open failed " + r);
                opened = true;

                for (int i = 1; i < audio.SampleCount; i++)
                {
                    length = demux.ReadSample(audio, i, ref sample);
                    Marshal.Copy(sample, 0, frame, length);
                    int n = SdAudio_Decode(frame, length, output, AacMaxFrameSamples, out outFreq);
                    if (n > 0) Append(output, pcm, n, channels, target, total, ref written, ref skip);
                }
                int last = SdAudio_End(output, AacMaxFrameSamples, out outFreq);
                if (last > 0) Append(output, pcm, last, channels, target, total, ref written, ref skip);

                // Anything not decoded stays silent at the end.
                return target.Finish();
            }
        }
        finally
        {
            if (opened) SdAudio_Close();
            foreach (IntPtr raw in blocks) Marshal.FreeHGlobal(raw);
        }
#else
        throw new NotSupportedException(Path.GetFileName(path) + ": .m4a needs the Wii U AAC decoder; use a .wav to test in the editor.");
#endif
    }

#if UNITY_WIIU && !UNITY_EDITOR
    // Copies n decoded frames (16-bit interleaved) to the target, dropping the first `skip` frames.
    static void Append(IntPtr output, short[] pcm, int n, int channels, Target target, int total, ref int written, ref int skip)
    {
        Marshal.Copy(output, pcm, 0, n * channels);
        int start = Math.Min(skip, n);
        skip -= start;
        int from = start * channels;
        int count = Math.Min(n * channels - from, total - written);
        if (count <= 0) return;
        target.Put(pcm, from, count, written);
        written += count;
    }

    static IntPtr Alloc(List<IntPtr> blocks, int size)
    {
        IntPtr raw = Marshal.AllocHGlobal(size + Alignment);
        blocks.Add(raw);
        return new IntPtr((raw.ToInt64() + Alignment - 1) & ~(long)(Alignment - 1));
    }
#endif
}
