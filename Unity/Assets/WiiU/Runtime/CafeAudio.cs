using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
#if UNITY_WIIU && !UNITY_EDITOR
using WiiU = UnityEngine.WiiU;
#endif

// Music from the SD card played by RPL/CafeAudioPlugin (AX voices) instead of Unity, so it can reach the GamePad.
// Unity mixes runtime clips (WavStream, WavLoader, M4aLoader) in FMOD's software mixer, which only sends GCADPCM clips
// to the GamePad, and a file loaded at run time can't be GCADPCM. AX mixes any voice to the TV and the GamePad.
//
//   CafeAudio.Available                              the plugin is there and AX started (Wii U only)
//   AudioClip clock = CafeAudio.OpenWav(track, path) the plugin opens the WAV; you get a silent "clock clip"
//   source.clip = clock; source.Play();              play the clock clip on an AudioSource as usual
//   CafePlayer.Play(source, 0, 0, 0)                 the voices follow that source: volume, TV / GamePad, stop
//   CafeAudio.CloseAll()                             when done
//
// The clock clip is silent and has the song's length and rate, so Unity's own play, pause, time, volume and
// speaker routing keep working on the source. A game with its own song clock uses CafeSongSync (ISongClock) instead
// of CafePlayer. The plugin reads a WAV straight from the SD card on its own thread on core 2; an .m4a is decoded once
// into the plugin's memory as 16-bit (OpenM4a). Two tracks play in sync: 0 (e.g. the song) and 1 (e.g. vocals).
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public static class CafeAudio
{
    public const int SongTrack = 0, VocalsTrack = 1;

    // Off: Use is false, so callers that check it play through Unity instead.
    public static bool Enabled = true;

    public static bool Available
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            if (!initTried)
            {
                initTried = true;
                try
                {
                    int r = CafeAudio_Init();
                    available = r == 0;
                    if (available) Debug.Log("CafeAudio: plugin ready");
                    else Debug.LogWarning("CafeAudio: CafeAudio_Init failed " + r);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("CafeAudio: no CafeAudioPlugin (" + e.GetType().Name + ")");
                }
            }
            return available;
#else
            return false;
#endif
        }
    }
    static bool initTried, available;

    public static bool Use { get { return Enabled && Available; } }

    // A file the plugin holds couldn't be read (the SD card was out): it plays silence until it's opened again.
    public static bool ReadFailed
    {
        get
        {
#if UNITY_WIIU && !UNITY_EDITOR
            return IsOpen && Stats[StatReadErrors] != readErrorsAtOpen;
#else
            return false;
#endif
        }
    }
    static int readErrorsAtOpen;

    // True while the plugin holds a track (opened and not closed yet).
    public static bool IsOpen { get; private set; }

#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("CafeAudioPlugin")] static extern int CafeAudio_Init();
    [DllImport("CafeAudioPlugin")] static extern int CafeAudio_OpenWav(int track, byte[] path, uint dataOffset, uint frames, int channels, int rate, int bits, int format, int blockAlign);
    [DllImport("CafeAudioPlugin")] static extern IntPtr CafeAudio_OpenMemory(int track, uint frames, int channels, int rate);
    [DllImport("CafeAudioPlugin")] static extern void CafeAudio_CloseAll();
    [DllImport("CafeAudioPlugin")] static extern void CafeAudio_PlayAt(double position, double delay);
    [DllImport("CafeAudioPlugin")] static extern void CafeAudio_SetLoop(double start, double end);
    [DllImport("CafeAudioPlugin")] static extern void CafeAudio_Stop();
    [DllImport("CafeAudioPlugin")] static extern void CafeAudio_SetMix(int track, float volume, float tv, float drc);
    [DllImport("CafeAudioPlugin")] static extern void CafeAudio_SetRate(float rate);
    [DllImport("CafeAudioPlugin")] static extern int CafeAudio_GetState();
    [DllImport("CafeAudioPlugin")] static extern double CafeAudio_GetPosition();
    [DllImport("CafeAudioPlugin")] static extern int CafeAudio_GetStats(int[] stats, int count);
#endif

    public const int StateStopped = 0, StateStarting = 1, StatePlaying = 2;

    // A WAV for the plugin to read from the SD card; its clock clip for the Unity source. Throws when it can't.
    public static AudioClip OpenWav(int track, string path)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        WavLoader.Wav wav = WavLoader.Open(path);   // the header only
        wav.stream.Dispose();
        if (wav.channels > 2) throw new FormatException(wav.name + ": " + wav.channels + " channels (the plugin plays mono and stereo)");
        if (wav.frames <= 0) throw new FormatException(wav.name + ": no audio data");
        byte[] utf8 = Encoding.UTF8.GetBytes(path + "\0");
        int r = CafeAudio_OpenWav(track, utf8, (uint)wav.dataOffset, (uint)wav.frames, wav.channels, wav.rate, wav.bits, wav.format, wav.blockAlign);
        if (r != 0) throw new Exception(wav.name + ": CafeAudio_OpenWav failed " + r);
        IsOpen = true;
        readErrorsAtOpen = Stats[StatReadErrors];
        Debug.LogFormat("CafeAudio: track {0} = {1} ({2} ch, {3} Hz, {4} bit, {5:0.0} s, from the SD card)",
            track, wav.name, wav.channels, wav.rate, wav.bits, wav.frames / (double)wav.rate);
        return ClockClip(wav.name, wav.frames, wav.rate);
#else
        throw new NotSupportedException("CafeAudio is Wii U only");
#endif
    }

    // An .m4a decoded into the plugin's memory; its clock clip. Throws when it can't (the track may be open then:
    // CloseAll).
    public static AudioClip OpenM4a(int track, string path)
    {
        int frames, rate;
        M4aLoader.LoadToCafe(path, track, out frames, out rate);
        IsOpen = true;
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        Debug.LogFormat("CafeAudio: track {0} = {1} ({2} Hz, {3:0.0} s, decoded into the plugin)", track, name, rate, frames / (double)rate);
        return ClockClip(name, frames, rate);
    }

    internal static IntPtr OpenMemory(int track, int frames, int channels, int rate)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        IsOpen = true;   // even if the decode fails later: CloseAll frees it
        // A track in memory never fails a read: start counting from here, so an earlier file's errors don't count.
        readErrorsAtOpen = Stats[StatReadErrors];
        return CafeAudio_OpenMemory(track, (uint)frames, channels, rate);
#else
        return IntPtr.Zero;
#endif
    }

    public static void CloseAll()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (IsOpen) CafeAudio_CloseAll();
#endif
        IsOpen = false;
#if UNITY_WIIU && !UNITY_EDITOR
        loopOn = false;   // CloseAll clears the plugin's loops with its tracks
#endif
        Owner = null;
        clocks.Clear();
    }

    // Who last started the voices (a CafeSongSync, CafePlayer): only that one stops them, so one starting while the
    // other winds down isn't cut off.
    internal static object Owner;

    // The clock clips of what the plugin holds now. A source with any other clip (an ordinary clip, a clip loaded
    // through Unity, a clip from before CloseAll) isn't the plugin's: nothing plays for it.
    static readonly System.Collections.Generic.HashSet<AudioClip> clocks = new System.Collections.Generic.HashSet<AudioClip>();
    public static bool IsClock(AudioClip clip) { return clip != null && IsOpen && clocks.Contains(clip); }

    // Silent, mono, the song's length and rate: what the source's time and the end of the song are measured on.
    // Streamed, so it costs no memory; the callback only clears the buffer.
    static AudioClip ClockClip(string name, int frames, int rate)
    {
        AudioClip clip = AudioClip.Create(name + " (CafeAudio clock)", frames, 1, rate, true, Silence, NoSeek);
        clocks.Add(clip);
        return clip;
    }
    static void Silence(float[] data) { Array.Clear(data, 0, data.Length); }
    static void NoSeek(int position) { }

#if UNITY_WIIU && !UNITY_EDITOR
    internal static void PlayAt(double position, double delay) { CafeAudio_PlayAt(position, delay); }
    internal static void Stop() { CafeAudio_Stop(); }
    // Seconds [start, end) repeat from the next PlayAt (end <= start: no loop). Stops the voices.
    // (Waits for the feeder's read in progress: skipped when there's no loop to clear.)
    internal static void SetLoop(double start, double end)
    {
        bool on = end > start;
        if (!on && !loopOn) return;
        loopOn = on;
        CafeAudio_SetLoop(start, end);
    }
    static bool loopOn;
    internal static void SetRate(float rate) { CafeAudio_SetRate(rate); }
    internal static int State { get { return CafeAudio_GetState(); } }
    internal static double Position { get { return CafeAudio_GetPosition(); } }
    static readonly int[] stats = new int[9];   // the layout is at CafeAudio_GetStats in the plugin's main.cpp
    const int StatReadErrors = 6;
    internal static int[] Stats { get { CafeAudio_GetStats(stats, stats.Length); return stats; } }

    // The source's volume and speakers (WiiU.AudioSourceOutput), copied to the track's voices.
    internal static void CopyMix(int track, AudioSource source)
    {
        if (source == null) { CafeAudio_SetMix(track, 0f, 0f, 0f); return; }
        WiiU.AudioOutput outputs = WiiU.AudioSourceOutput.Query(source);
        float tv = ((int)outputs & (int)WiiU.AudioOutput.TV) != 0 ? 1f : 0f;
        float drc = ((int)outputs & (int)WiiU.AudioOutput.GamePad) != 0 ? 1f : 0f;
        if (tv == 0f && drc == 0f) tv = 1f;   // nothing assigned reads as Unity's default, the TV
        float volume = source.mute ? 0f : source.volume;
        CafeAudio_SetMix(track, volume, tv, drc);
    }
#endif
}

// The song clock CafeSongSync follows. A game whose song player already has these three members only adds
// ": ISongClock" to it.
public interface ISongClock
{
    bool IsPaused { get; }
    double GetSongTime();
    // The song position `lead` seconds from now (negative = the song's own start lead) and the delay until it.
    bool GetStart(double lead, out double position, out double delay);
}

// Keeps the plugin's voices on a song clock (ISongClock). The game's song manager calls Update once a frame (also
// while paused) and Stop when the song stops.
//
// Start: the voices are asked to start Lead seconds from now at the song time the clock will have then (a negative
// time = the song's own start lead: the plugin waits). After that the plugin's position is compared with the clock
// (averaged: the clock moves in Unity's audio-block steps): small differences are slewed with the playback rate
// (at most MaxSlew, a few cents of pitch), large ones (a hitch, a resume) restart the voices at the right place.
public class CafeSongSync
{
    const double Lead = 0.15;          // seconds between asking for a start and the start (the plugin fills its ring)
    const double Resync = 0.1;         // further off than this: restart at the clock
    const double DeadZone = 0.004;
    const double SlewGain = 0.5;       // rate change per second of difference
    const float MaxSlew = 0.005f;      // 0.5 % (~9 cents)
    const double Settle = 0.3;         // readings right after a start aren't averaged in yet

    public bool Log = true;
    // + = the plugin plays this much later than the clock (to match what the Unity song sounded like, if needed).
    public double OffsetSeconds;

    bool requested;
    double settleUntil, nextLog, retryAt;
    double average;
    bool averageValid;
    float rate = 1f;
    int resyncs;

    public void Reset()
    {
        requested = false;
        averageValid = false;
        rate = 1f;
        resyncs = 0;
        nextLog = 0;
    }

    public void Stop()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (requested && CafeAudio.IsOpen && CafeAudio.Owner == this) CafeAudio.Stop();
#endif
        requested = false;
        averageValid = false;
    }

    public void Update(ISongClock player, AudioSource song, AudioSource vocals)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        // Only for a song whose clip is the plugin's clock: otherwise an ordinary clip played after a plugin song would
        // start the previous song's voices here.
        if (player == null || song == null || !CafeAudio.IsClock(song.clip))
        {
            if (requested) Stop();
            return;
        }
        CafeAudio.CopyMix(CafeAudio.SongTrack, song);
        CafeAudio.CopyMix(CafeAudio.VocalsTrack, vocals);

        double now = Time.realtimeSinceStartup;
        if (player.IsPaused)
        {
            if (requested) Stop();
            return;
        }

        int state = CafeAudio.State;
        if (!requested || state == CafeAudio.StateStopped)
        {
            // Not started yet, or stopped (a resume, a dropped voice): start at where the clock will be after Lead.
            if (requested)
            {
                if (now < retryAt) return;
                retryAt = now + 1.0;
                Debug.LogWarning("CafeAudio: the voices stopped by themselves (dropped, or no free AX voice); starting them again");
            }
            StartAt(player, now);
            return;
        }
        if (state != CafeAudio.StatePlaying)
        {
            if (now > settleUntil + 2.0) { Debug.LogWarning("CafeAudio: the start is taking over 2 s; asking again"); StartAt(player, now); }
            return;
        }
        if (now < settleUntil) return;

        double clock = player.GetSongTime() - OffsetSeconds;
        double position = CafeAudio.Position;
        if (position < 0.0 || clock < 0.0) return;
        double error = position - clock;   // + = the plugin is ahead
        if (!averageValid || Math.Abs(error - average) > Resync) { average = error; averageValid = true; }
        else average += (error - average) * 0.1;

        if (Math.Abs(average) > Resync)
        {
            resyncs++;
            Debug.LogFormat("CafeAudio: {0:+0;-0} ms off the clock at {1:0.000} s, starting again there", average * 1000.0, clock);
            StartAt(player, now);
            return;
        }

        float want = Math.Abs(average) < DeadZone ? 1f : 1f - Mathf.Clamp((float)(average * SlewGain), -MaxSlew, MaxSlew);
        if (want != rate) { rate = want; CafeAudio.SetRate(rate); }

        if (Log && now >= nextLog)
        {
            nextLog = now + 5.0;
            int[] s = CafeAudio.Stats;
            Debug.LogFormat("CafeAudio: song {0:0.000} s, AX {1:0.000} s, off {2:+0.0;-0.0} ms, rate {3:0.0000} | AX {4} Hz, {5} starts ({6} resyncs, last {7:0.0} ms late), {8} underruns, {9} dropped voices, {10} read errors, {11:0.00} s buffered",
                clock, position, average * 1000.0, rate, s[1], s[2], resyncs, s[7] / 1000.0, s[3], s[4], s[6],
                song != null && song.clip != null ? s[8] / (double)song.clip.frequency : 0.0);
        }
#endif
    }

#if UNITY_WIIU && !UNITY_EDITOR
    void StartAt(ISongClock player, double now)
    {
        double at, delay;
        if (!player.GetStart(Lead, out at, out delay)) return;
        CafeAudio.SetLoop(0, 0);   // a CafePlayer may have looped these tracks
        CafeAudio.Owner = this;
        CafeAudio.PlayAt(at - OffsetSeconds, delay);
        requested = true;
        settleUntil = now + delay + Settle;
        averageValid = false;
        rate = 1f;
        CafeAudio.SetRate(1f);
    }
#endif
}

// Plays the plugin's tracks following an AudioSource that plays their clock clip. Whatever stops the source (Stop, a
// new clip, the scene unloading) stops the voices too, and the voices take the source's volume and TV / GamePad
// routing every frame. The plugin loops [loopStart, loopEnd) itself (seconds; loopEnd <= loopStart: no loop).
public class CafePlayer : MonoBehaviour
{
    const double Lead = 0.05;
    const float StartGrace = 0.25f;   // the source may not read as playing on the frame it was started

    static CafePlayer instance;
    AudioSource source;
    float startedAt;
    bool playing;

    public static void Play(AudioSource source, double position, double loopStart, double loopEnd)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (source == null || !CafeAudio.IsOpen) return;
        if (instance == null)
        {
            GameObject go = new GameObject("CafePlayer");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            instance = go.AddComponent<CafePlayer>();
        }
        instance.source = source;
        instance.startedAt = Time.unscaledTime;
        instance.playing = true;
        CafeAudio.CopyMix(CafeAudio.SongTrack, source);
        CafeAudio.CopyMix(CafeAudio.VocalsTrack, source);
        CafeAudio.SetLoop(loopStart, loopEnd);
        CafeAudio.Owner = instance;
        CafeAudio.PlayAt(position, Lead);
        Debug.LogFormat("CafeAudio: playing from {0:0.0} s, looping {1:0.0}-{2:0.0} s", position, loopStart, loopEnd);
#endif
    }

#if UNITY_WIIU && !UNITY_EDITOR
    void Update()
    {
        if (!playing) return;
        if (CafeAudio.Owner != (object)this || !CafeAudio.IsOpen) { playing = false; return; }   // a song took the voices
        bool sourcePlays = source != null && source.isPlaying && CafeAudio.IsClock(source.clip);
        if (!sourcePlays && Time.unscaledTime - startedAt > StartGrace)
        {
            playing = false;
            CafeAudio.Stop();
            return;
        }
        if (source == null) return;
        CafeAudio.CopyMix(CafeAudio.SongTrack, source);
        CafeAudio.CopyMix(CafeAudio.VocalsTrack, source);
    }
#endif
}
