using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

// Plays an H.264 + AAC MP4 from the SD card (or any path) on the Wii U decoders.
// Mp4Demuxer reads frames; a video thread feeds them to SdVideo_* and an audio thread to SdAudio_*
// (both in SdCardPlugin.rpl). Decoded audio goes into a ring buffer read by a streaming AudioClip.
// Update() takes the video frame that is due on the audio clock (AudioSource.timeSamples),
// uploads its Y and UV planes and converts them to RGB into Texture (a RenderTexture) with the
// Hidden/SdVideoNV12 shader. Without an audio track the system timer is the clock.
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public class SdVideoPlayer : MonoBehaviour
{
#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("SdCardPlugin")] static extern int SdVideo_MemoryRequirement(int profile, int level, int width, int height, int[] info);
    [DllImport("SdCardPlugin")] static extern int SdVideo_CheckMemory(IntPtr ptr, int size);
    [DllImport("SdCardPlugin")] static extern int SdVideo_Open(IntPtr work, int workSize, IntPtr[] frames, int frameCount, int width, int height);
    [DllImport("SdCardPlugin")] static extern int SdVideo_Decode(IntPtr bitstream, int length, double pts);
    [DllImport("SdCardPlugin")] static extern int SdVideo_EndOfStream();
    [DllImport("SdCardPlugin")] static extern int SdVideo_AcquireFrame(double time, int[] info, out IntPtr y, out IntPtr uv, out double pts);
    [DllImport("SdCardPlugin")] static extern void SdVideo_GetStats(int[] stats);
    [DllImport("SdCardPlugin")] static extern void SdVideo_Close();

    [DllImport("SdCardPlugin")] static extern int SdAudio_MemoryRequirement(int freqIndex, int channels, out int workSize);
    [DllImport("SdCardPlugin")] static extern int SdAudio_Open(IntPtr work, int workSize, IntPtr pcmMem, int freqIndex, int channels, int heAac, IntPtr firstFrame, int firstLength);
    [DllImport("SdCardPlugin")] static extern int SdAudio_Decode(IntPtr frame, int length, IntPtr output, int capacityFrames, out int outFreqIndex);
    [DllImport("SdCardPlugin")] static extern int SdAudio_End(IntPtr output, int capacityFrames, out int outFreqIndex);
    [DllImport("SdCardPlugin")] static extern int SdAudio_LastPcmBytes();
    [DllImport("SdCardPlugin")] static extern void SdAudio_Close();
#endif

    const int Alignment = 256;
    const int AacMaxFrameSamples = 2048;                    // HE-AAC; AAC-LC is 1024
    const int AacPcmMemBytes = AacMaxFrameSamples * 2 * 6;  // matches SDAUDIO_PCM_MEM_BYTES in audio.cpp
    static readonly int[] AacRates = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000 };

    public int PoolFrames = 12;             // decoder keeps 5 for reordering; the rest is queue + the displayed frame
    public bool FlipY = true;
    public bool PlayAudio = true;
    public float AudioBufferSeconds = 2f;   // ring buffer size
    public float AudioPrebufferSeconds = 0.5f;
    // Without the video's own sound: the picture follows this clock (seconds), e.g. the song time in gameplay.
    // Null = the system timer from Play().
    public Func<double> Clock;

    public RenderTexture Texture { get; private set; }
    public bool IsOpen { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool HasAudio { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double Duration { get; private set; }
    public double Time { get; private set; }
    public string LastError { get; private set; }
    public int FramesShown { get; private set; }
    public float LastUploadMs { get; private set; }

    private Mp4Demuxer demux;
    private Mp4Demuxer.Track video, audio;
    private readonly List<IntPtr> rawBlocks = new List<IntPtr>();
    private IntPtr work, bitstream;
    private IntPtr[] frames;
    private int bitstreamSize;
    private Thread decodeThread;
    private volatile bool stopDecoding;
    private volatile bool decodeDone;
    private volatile string decodeError;
    private double startTime, lastPts;
    private Texture2D yTex, uvTex;
    private Material material;
    private bool uvInterleaved;
    private readonly int[] info = new int[8];
    private readonly int[] stats = new int[8];
    // The decoders are single instance: only the player that opened one closes it, so a second player's Close (or
    // Open, which closes first) doesn't pull them away from the first.
    private bool videoDecoderOpen, audioDecoderOpen;
    // Play after the video has ended opens the file again (see Play), so the path is kept.
    private string openedPath;
    private bool played;

    static readonly int UVTexId = Shader.PropertyToID("_UVTex");
    static readonly int ScaleId = Shader.PropertyToID("_Scale");
    static readonly int FlipId = Shader.PropertyToID("_Flip");

    // audio
    private IntPtr aacWork, aacPcm, aacFrame, aacOut;
    private int audioRate, audioChannels, audioFrameSamples, audioSkipFrames, audioTotalFrames;
    private Thread audioThread;
    private volatile bool audioDone;
    private volatile string audioError;
    private AudioSource audioSource;
    private AudioClip audioClip;
    private bool audioStarted;
    private float[] ring;
    private int ringRead, ringWrite, ringCount;
    private readonly object ringLock = new object();
    private long framesConsumed;
    private int underruns, audioDecodeErrors, audioOutFreqIndex;

    // Opens the file and sets up the decoders. Returns false and sets LastError on failure.
    public bool Open(string path)
    {
        Close();
        LastError = null;
        decodeError = null;
        audioError = null;
        try
        {
            demux = new Mp4Demuxer(path);
            video = demux.FindTrack("vide");
            if (video == null || video.Codec != "avc1")
                throw new Exception("no H.264 video track");
            if (video.AvcLevel > 41)
                throw new Exception("H.264 level " + (video.AvcLevel / 10.0) + " is above the Wii U limit of 4.1");

            Width = video.Width;
            Height = video.Height;
            Duration = video.DurationSeconds;
            lastPts = 0;
            for (int i = 0; i < video.SampleCount; i++)
                lastPts = Math.Max(lastPts, video.TimeSeconds(i));

            OpenDecoder();

            audio = PlayAudio ? demux.FindTrack("soun") : null;
            if (audio != null)
            {
                try
                {
                    OpenAudio();
                    HasAudio = true;
                }
                catch (Exception e)
                {
                    // Play the picture anyway, on the system timer.
                    audioError = "audio disabled: " + e.GetType().Name + ": " + e.Message;
                    Debug.LogWarning("SdVideoPlayer: " + audioError);
                    audio = null;
                }
            }

            IsOpen = true;
            openedPath = path;
            played = false;
            return true;
        }
        catch (Exception e)
        {
            LastError = e.GetType().Name + ": " + e.Message;
            Close();
            return false;
        }
    }

    // Plays from the start. After the video has ended it opens the file again: the decoders were told the stream ended,
    // and the first AAC frame went to SdAudio_Open, so they can't simply run once more. Texture is then a new object.
    public void Play()
    {
        if (!IsOpen || IsPlaying)
            return;
        if (played && !Open(openedPath))
            return;
        played = true;
        stopDecoding = false;
        decodeDone = false;
        decodeError = null;
        decodeThread = new Thread(DecodeLoop);
        decodeThread.IsBackground = true;
        decodeThread.Name = "SdVideoDecode";
        decodeThread.Start();

        if (HasAudio)
        {
            audioDone = false;
            audioThread = new Thread(AudioLoop);
            audioThread.IsBackground = true;
            audioThread.Name = "SdAudioDecode";
            audioThread.Start();
        }

        audioStarted = false;
        startTime = UnityEngine.Time.realtimeSinceStartup;
        Time = 0;
        FramesShown = 0;
        IsPlaying = true;
    }

    public string Stats()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (IsOpen)
            SdVideo_GetStats(stats);
#endif
        string s = string.Format("t={0:F2}s shown={1} decoded={2} output={3} dropped={4} ready={5} free={6} lastExec=0x{7:X} lastErr=0x{8:X} upload={9:F1}ms",
            Time, FramesShown, stats[0], stats[1], stats[2], stats[3], stats[4], stats[5], stats[6], LastUploadMs);
        if (HasAudio)
        {
            int buffered;
            lock (ringLock) buffered = ringCount;
            s += string.Format(" | audio {0}Hz {1}ch started={2} buffered={3:F2}s consumed={4:F2}s timeSamples={5:F2}s underruns={6} decodeErr={7} pcmBytes={8} outFreq={9}",
                audioRate, audioChannels, audioStarted, (double)buffered / audioChannels / audioRate,
                (double)framesConsumed / audioRate, audioSource != null ? (double)audioSource.timeSamples / audioRate : 0,
                underruns, audioDecodeErrors, PcmBytes(), audioOutFreqIndex);
        }
        if (decodeError != null)
            s += " decodeError=" + decodeError;
        if (audioError != null)
            s += " audioError=" + audioError;
        return s;
    }

    int PcmBytes()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        return SdAudio_LastPcmBytes();
#else
        return 0;
#endif
    }

    void OpenDecoder()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        int r = SdVideo_MemoryRequirement(video.AvcProfile, video.AvcLevel, Width, Height, info);
        if (r != 0)
            throw new Exception("SdVideo_MemoryRequirement failed 0x" + r.ToString("X"));
        int workSize = info[0], frameSize = info[1];

        work = AllocDecoderMemory(workSize);
        frames = new IntPtr[PoolFrames];
        for (int i = 0; i < PoolFrames; i++)
            frames[i] = AllocDecoderMemory(frameSize);

        int spsPps = 0;
        foreach (byte[] s in video.Sps) spsPps += 4 + s.Length;
        foreach (byte[] p in video.Pps) spsPps += 4 + p.Length;
        bitstreamSize = video.MaxSampleSize * 2 + spsPps + 1024;
        bitstream = AllocAligned(bitstreamSize);

        r = SdVideo_Open(work, workSize, frames, PoolFrames, Width, Height);
        if (r != 0)
            throw new Exception("SdVideo_Open failed 0x" + r.ToString("X"));
        videoDecoderOpen = true;
        Debug.Log(string.Format("SdVideoPlayer: {0}x{1} profile {2} level {3}, work {4} KB, {5} frames x {6} KB",
            Width, Height, video.AvcProfile, video.AvcLevel, workSize / 1024, PoolFrames, frameSize / 1024));
#else
        throw new NotSupportedException("SdVideoPlayer only decodes on Wii U");
#endif
    }

    void OpenAudio()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (audio.Codec != "mp4a" || audio.SampleCount < 2)
            throw new Exception("audio track is " + audio.Codec + ", not AAC");
        if (audio.AacObjectType != 2 && audio.AacObjectType != 5)
            throw new Exception("AAC object type " + audio.AacObjectType + " (only AAC-LC and HE-AAC)");
        if (audio.AacFreqIndex >= AacRates.Length)
            throw new Exception("AAC frequency index " + audio.AacFreqIndex);
        if (audio.AacChannels < 1 || audio.AacChannels > 2)
            throw new Exception(audio.AacChannels + " audio channels (only mono and stereo)");

        bool he = audio.AacObjectType == 5;
        audioChannels = audio.AacChannels;
        audioFrameSamples = he ? 2048 : 1024;
        audioRate = AacRates[audio.AacFreqIndex] * (he ? 2 : 1);
        // The edit list start (encoder delay) is in track timescale units.
        audioSkipFrames = (int)(audio.MediaStart * audioRate / Math.Max(1, audio.Timescale));
        audioTotalFrames = audio.SampleCount * audioFrameSamples - audioSkipFrames;

        int workSize;
        int r = SdAudio_MemoryRequirement(audio.AacFreqIndex, audioChannels, out workSize);
        if (r != 0)
            throw new Exception("SdAudio_MemoryRequirement failed " + r);
        aacWork = AllocAligned(workSize);
        aacPcm = AllocAligned(AacPcmMemBytes);
        aacFrame = AllocAligned(Math.Max(audio.MaxSampleSize, 1600) + 64);
        aacOut = AllocAligned(AacMaxFrameSamples * audioChannels * 2);

        byte[] first = demux.ReadSample(audio, 0);
        Marshal.Copy(first, 0, aacFrame, first.Length);
        r = SdAudio_Open(aacWork, workSize, aacPcm, audio.AacFreqIndex, audioChannels, he ? 1 : 0, aacFrame, first.Length);
        if (r != 0)
            throw new Exception("SdAudio_Open failed " + r + (r == -10 ? " (the AAC decoder is in use: another SdVideoPlayer or M4aLoader)" : ""));
        audioDecoderOpen = true;

        ring = new float[(int)(AudioBufferSeconds * audioRate) * audioChannels];
        ringRead = ringWrite = ringCount = 0;
        framesConsumed = 0;
        underruns = audioDecodeErrors = 0;

        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.playOnAwake = false;
        SettingsChanged -= ApplyAudioSettings;
        SettingsChanged += ApplyAudioSettings;
        ApplyAudioSettings();
        Debug.Log(string.Format("SdVideoPlayer: audio {0} {1} Hz {2} ch, skip {3} frames, work {4} bytes",
            he ? "HE-AAC" : "AAC-LC", audioRate, audioChannels, audioSkipFrames, workSize));
#else
        throw new NotSupportedException("SdVideoPlayer only decodes on Wii U");
#endif
    }

    // Game hooks: set these to use the game's own music volume and audio routing.
    public static System.Func<float> MusicVolume = () => 1f;
    public static System.Action<AudioSource> RouteMusic;
    public static event System.Action SettingsChanged;
    public static void NotifySettingsChanged() { if (SettingsChanged != null) SettingsChanged(); }

    public void ApplyAudioSettings()
    {
        if (audioSource == null) return;
        audioSource.volume = MusicVolume();
        if (RouteMusic != null) RouteMusic(audioSource);
    }

#if UNITY_WIIU && !UNITY_EDITOR
    // Decoder memory must not cross a 256 MB physical boundary; retry while holding bad blocks so we get new ones.
    IntPtr AllocDecoderMemory(int size)
    {
        List<IntPtr> rejected = new List<IntPtr>();
        try
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                IntPtr p = AllocAligned(size);
                if (SdVideo_CheckMemory(p, size) == 0)
                    return p;
                rejected.Add(p);
            }
            throw new OutOfMemoryException("no decoder-usable block of " + size + " bytes");
        }
        finally
        {
            foreach (IntPtr p in rejected)
                FreeAligned(p);
        }
    }
#endif

    IntPtr AllocAligned(int size)
    {
        IntPtr raw = Marshal.AllocHGlobal(size + Alignment);
        rawBlocks.Add(raw);
        long aligned = (raw.ToInt64() + Alignment - 1) & ~(long)(Alignment - 1);
        return new IntPtr(aligned);
    }

    void FreeAligned(IntPtr aligned)
    {
        for (int i = 0; i < rawBlocks.Count; i++)
        {
            long raw = rawBlocks[i].ToInt64();
            if (aligned.ToInt64() >= raw && aligned.ToInt64() < raw + Alignment)
            {
                Marshal.FreeHGlobal(rawBlocks[i]);
                rawBlocks.RemoveAt(i);
                return;
            }
        }
    }

    // Video thread: read each frame in decode order and hand it to the hardware decoder.
    // Timestamps are on the movie timeline (edit list applied), so the first frame is at 0.
    void DecodeLoop()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        byte[] buf = null;
        try
        {
            for (int i = 0; i < video.SampleCount && !stopDecoding; i++)
            {
                int len = demux.ReadVideoSampleAnnexB(video, i, ref buf);
                if (len > bitstreamSize)
                    throw new Exception("frame " + i + " is " + len + " bytes, buffer is " + bitstreamSize);
                Marshal.Copy(buf, 0, bitstream, len);

                int r;
                while ((r = SdVideo_Decode(bitstream, len, video.TimeSeconds(i))) == -2 && !stopDecoding)
                    Thread.Sleep(2);
                if (r == -3 || r == -1)
                    throw new Exception("SdVideo_Decode failed at frame " + i + " (" + r + ")");
            }

            if (!stopDecoding)
                SdVideo_EndOfStream();
        }
        catch (Exception e)
        {
            decodeError = e.GetType().Name + ": " + e.Message;
        }
#endif
        decodeDone = true;
    }

    // Audio thread: decode AAC frames (frame 0 went to SdAudio_Open) into the ring buffer.
    void AudioLoop()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        short[] pcm = new short[AacMaxFrameSamples * audioChannels];
        byte[] sample = null;   // reused for every frame
        int skip = audioSkipFrames;
        try
        {
            for (int i = 1; i < audio.SampleCount && !stopDecoding; i++)
            {
                int length = demux.ReadSample(audio, i, ref sample);
                Marshal.Copy(sample, 0, aacFrame, length);
                int n = SdAudio_Decode(aacFrame, length, aacOut, AacMaxFrameSamples, out audioOutFreqIndex);
                if (n < 0)
                {
                    audioDecodeErrors++;
                    continue;
                }
                skip = PushPcm(pcm, n, skip);
            }
            if (!stopDecoding)
            {
                int n = SdAudio_End(aacOut, AacMaxFrameSamples, out audioOutFreqIndex);
                if (n > 0)
                    PushPcm(pcm, n, skip);
            }
        }
        catch (Exception e)
        {
            audioError = e.GetType().Name + ": " + e.Message;
        }
#endif
        audioDone = true;
    }

    // Converts n interleaved frames from aacOut to float and writes them to the ring, waiting for space.
    // The first `skip` frames (encoder delay from the edit list) are dropped. Returns the remaining skip.
    int PushPcm(short[] pcm, int n, int skip)
    {
        int ch = audioChannels;
        Marshal.Copy(aacOut, pcm, 0, n * ch);

        int start = Math.Min(skip, n);
        skip -= start;
        int samples = (n - start) * ch;
        int pos = start * ch;

        while (samples > 0 && !stopDecoding)
        {
            int written = 0;
            lock (ringLock)
            {
                int space = ring.Length - ringCount;
                int count = Math.Min(space, samples);
                for (int k = 0; k < count; k++)
                {
                    ring[ringWrite] = pcm[pos + k] / 32768f;
                    if (++ringWrite == ring.Length) ringWrite = 0;
                }
                ringCount += count;
                written = count;
            }
            pos += written;
            samples -= written;
            if (samples > 0)
                Thread.Sleep(5);
        }
        return skip;
    }

    // Unity's streaming AudioClip callback (may run off the main thread).
    void OnAudioRead(float[] data)
    {
        int got;
        lock (ringLock)
        {
            got = Math.Min(ringCount, data.Length);
            for (int k = 0; k < got; k++)
            {
                data[k] = ring[ringRead];
                if (++ringRead == ring.Length) ringRead = 0;
            }
            ringCount -= got;
        }
        for (int k = got; k < data.Length; k++)
            data[k] = 0f;
        if (got < data.Length && !audioDone)
            underruns++;
        framesConsumed += data.Length / audioChannels;
    }

    void StartAudio()
    {
        audioClip = AudioClip.Create("SdVideoAudio", Math.Max(1, audioTotalFrames), audioChannels, audioRate, true, OnAudioRead);
        audioSource.clip = audioClip;
        audioSource.Play();
        audioStarted = true;
    }

    void Update()
    {
        if (!IsPlaying)
            return;

        if (HasAudio)
        {
            if (!audioStarted)
            {
                int buffered;
                lock (ringLock) buffered = ringCount;
                if (buffered >= AudioPrebufferSeconds * audioRate * audioChannels || audioDone)
                    StartAudio();
            }
            // The picture follows the audio clock; it waits at 0 until the sound starts.
            Time = audioStarted ? (double)audioSource.timeSamples / audioRate : 0;
        }
        else
        {
            Time = Clock != null ? Clock() : UnityEngine.Time.realtimeSinceStartup - startTime;
        }

#if UNITY_WIIU && !UNITY_EDITOR
        IntPtr y, uv;
        double pts;
        if (SdVideo_AcquireFrame(Time, info, out y, out uv, out pts) == 1)
        {
            float t0 = UnityEngine.Time.realtimeSinceStartup;
            try
            {
                Upload(y, uv);
            }
            catch (Exception e)
            {
                LastError = "Upload: " + e.GetType().Name + ": " + e.Message;
                Stop();
                return;
            }
            LastUploadMs = (UnityEngine.Time.realtimeSinceStartup - t0) * 1000f;
            FramesShown++;
        }

        bool videoFinished = false;
        if (decodeDone)
        {
            SdVideo_GetStats(stats);
            videoFinished = stats[3] == 0 && Time > lastPts;
        }
        bool audioFinished = !HasAudio || (audioDone && audioStarted && !audioSource.isPlaying);
        if (videoFinished && audioFinished)
            Stop();
#endif
    }

    void Stop()
    {
        IsPlaying = false;
        if (audioSource != null)
            audioSource.Stop();
    }

    void Upload(IntPtr y, IntPtr uv)
    {
        int pitch = info[0], alignedH = info[1], width = info[2], height = info[3];
        int cropL = info[4], cropR = info[5], cropT = info[6], cropB = info[7];
        int visW = width - cropL - cropR, visH = height - cropT - cropB;

        if (yTex == null)
            CreateTextures(pitch, alignedH, visW, visH);

        yTex.LoadRawTextureData(y, pitch * alignedH);
        yTex.Apply(false, false);
        uvTex.LoadRawTextureData(uv, pitch * alignedH / 2);
        uvTex.Apply(false, false);

        material.SetTexture(UVTexId, uvTex);
        material.SetVector(ScaleId, new Vector4((float)visW / pitch, (float)visH / alignedH, (float)cropL / pitch, (float)cropT / alignedH));
        material.SetFloat(FlipId, FlipY ? 1f : 0f);
        Graphics.Blit(yTex, Texture, material);
    }

    void CreateTextures(int pitch, int alignedH, int visW, int visH)
    {
        Shader shader = Shader.Find("Hidden/SdVideoNV12");
        if (shader == null)
            throw new Exception("Hidden/SdVideoNV12 shader not found (Assets/WiiU/Resources/SdVideoNV12.shader)");
        material = new Material(shader);

        bool r8 = SystemInfo.SupportsTextureFormat(TextureFormat.R8);
        uvInterleaved = !SystemInfo.SupportsTextureFormat(TextureFormat.RG16);

        yTex = new Texture2D(pitch, alignedH, r8 ? TextureFormat.R8 : TextureFormat.Alpha8, false, true);
        yTex.wrapMode = TextureWrapMode.Clamp;
        yTex.filterMode = FilterMode.Bilinear;

        if (uvInterleaved)
        {
            uvTex = new Texture2D(pitch, alignedH / 2, TextureFormat.Alpha8, false, true);
            uvTex.filterMode = FilterMode.Point;
        }
        else
        {
            uvTex = new Texture2D(pitch / 2, alignedH / 2, TextureFormat.RG16, false, true);
            uvTex.filterMode = FilterMode.Bilinear;
        }
        uvTex.wrapMode = TextureWrapMode.Clamp;

        material.SetFloat("_YAlpha", r8 ? 0f : 1f);
        material.SetFloat("_UVInterleaved", uvInterleaved ? 1f : 0f);
        material.SetFloat("_UVPitch", pitch);

        Texture = new RenderTexture(visW, visH, 0, RenderTextureFormat.ARGB32);
        Texture.Create();
        Debug.Log(string.Format("SdVideoPlayer: textures Y {0} {1}x{2}, UV {3} {4}x{5}, output {6}x{7}",
            yTex.format, yTex.width, yTex.height, uvTex.format, uvTex.width, uvTex.height, visW, visH));
    }

    public void Close()
    {
        SettingsChanged -= ApplyAudioSettings;
        Stop();
        stopDecoding = true;
        if (decodeThread != null)
        {
            decodeThread.Join(2000);
            decodeThread = null;
        }
        if (audioThread != null)
        {
            audioThread.Join(2000);
            audioThread = null;
        }
#if UNITY_WIIU && !UNITY_EDITOR
        if (videoDecoderOpen) SdVideo_Close();
        if (audioDecoderOpen) SdAudio_Close();
#endif
        videoDecoderOpen = audioDecoderOpen = false;
        IsOpen = false;
        HasAudio = false;
        foreach (IntPtr raw in rawBlocks)
            Marshal.FreeHGlobal(raw);
        rawBlocks.Clear();
        if (demux != null)
        {
            demux.Dispose();
            demux = null;
        }
        if (audioSource != null) Destroy(audioSource);
        if (audioClip != null) Destroy(audioClip);
        if (yTex != null) Destroy(yTex);
        if (uvTex != null) Destroy(uvTex);
        if (material != null) Destroy(material);
        if (Texture != null)
        {
            Texture.Release();
            Destroy(Texture);   // Release only frees the GPU memory; the RenderTexture object would stay behind
        }
        audioSource = null;
        audioClip = null;
        yTex = uvTex = null;
        material = null;
        Texture = null;
    }

    void OnDestroy()
    {
        Close();
    }
}
