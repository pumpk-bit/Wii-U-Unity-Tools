using System;
using UnityEngine;
#if UNITY_WIIU && !UNITY_EDITOR
using WiiU = UnityEngine.WiiU;
#endif

// How to use CafeAudioPlugin: music from the SD card that plays on the TV AND the GamePad.
//
// Clips loaded at run time (WavLoader, WavStream) only play on the TV: Unity's mixer sends nothing but GCADPCM clips
// to the GamePad. CafeAudio plays the file through the Wii U's own mixer (AX) instead, which can send it to both.
//
// Setup
//   1. Put a WAV on the SD card: example/song.wav (mono or stereo, PCM 8/16/24/32-bit or float).
//      In the editor it's <project>/SD/example/song.wav.
//   2. Add this component to any GameObject and build for Wii U. The GamePad's + button toggles the GamePad speaker.
//   In the editor CafeAudio isn't available, so the example plays the same file through Unity (WavStream) instead.
public class CafeAudioExample : MonoBehaviour
{
    public string SongFile = "example/song.wav";
    public bool Loop = true;

    AudioSource source;
    WavStream fallback;
    bool onGamePad = true;
    string status = "";

    void Start()
    {
        source = gameObject.AddComponent<AudioSource>();

        // ---- Step 1: the SD card ---------------------------------------------------------------------------------
        if (!SdCard.Mount()) { status = "No SD card: " + SdCard.Describe(SdCard.LastStatus); return; }
        string path;
        try { path = SdCard.GetPath(SongFile); }
        catch (Exception e) { status = e.Message; return; }

        // ---- Step 2: is the plugin there? ------------------------------------------------------------------------
        // Available starts AX voices the first time it's read. False in the editor, or without CafeAudioPlugin.rpl.
        if (!CafeAudio.Available)
        {
            // The same song through Unity: TV only on Wii U.
            try
            {
                fallback = WavStream.Open(path);
                source.clip = fallback.Clip;
                source.loop = Loop;
                source.Play();
                status = "CafeAudio isn't available here: playing " + SongFile + " through Unity (TV only)";
            }
            catch (Exception e) { status = "Couldn't play " + SongFile + ": " + e.Message; }
            return;
        }

        // ---- Step 3: open the song -------------------------------------------------------------------------------
        // The plugin reads the WAV from the card on its own thread. What comes back is a "clock clip": silent, with
        // the song's length and rate. Track 0 is the main track; track 1 can hold a second file that plays in sync
        // (vocals, say). OpenM4a does the same for an .m4a, decoded into memory first.
        AudioClip clock;
        try { clock = CafeAudio.OpenWav(CafeAudio.SongTrack, path); }
        catch (Exception e) { status = "Couldn't open " + SongFile + ": " + e.Message; return; }

        // ---- Step 4: play the clock clip on an AudioSource -------------------------------------------------------
        // The AudioSource is the remote control: its volume, mute, Stop and TV / GamePad routing all apply to the
        // music, and source.time is the song position.
        source.clip = clock;
        source.loop = Loop;
        Route();
        source.Play();

        // ---- Step 5: let the voices follow the source ------------------------------------------------------------
        // Position 0 = from the start. A loop range (seconds) repeats inside the plugin: here the whole song.
        double length = clock.samples / (double)clock.frequency;
        CafePlayer.Play(source, 0, 0, Loop ? length : 0);
        status = "Playing " + SongFile + " through AX (" + length.ToString("0.0") + " s)";
    }

    // ---- Step 6: speakers -----------------------------------------------------------------------------------------
    // Route the AudioSource the usual Unity way; the plugin copies it every frame.
    void Route()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        WiiU.AudioSourceOutput.Assign(source, onGamePad ? WiiU.AudioOutput.TV | WiiU.AudioOutput.GamePad : WiiU.AudioOutput.TV);
#endif
    }

    void Update()
    {
#if UNITY_WIIU && !UNITY_EDITOR
        WiiU.GamePadState pad = WiiU.GamePad.access.state;
        if (CafeAudio.IsOpen && pad.gamePadErr == WiiU.GamePadError.None && pad.IsTriggered(WiiU.GamePadButton.Plus))
        {
            onGamePad = !onGamePad;
            Route();
        }
#endif
        // ---- Step 7: a pulled SD card ----------------------------------------------------------------------------
        // The plugin plays silence once a read fails; stop and let go of the file.
        if (CafeAudio.ReadFailed)
        {
            source.Stop();
            CafeAudio.CloseAll();
            status = "The SD card was pulled: stopped";
        }
    }

    // ---- Step 8: clean up -----------------------------------------------------------------------------------------
    // Stopping the source stops the voices; CloseAll closes the file and frees the voices.
    void OnDestroy()
    {
        if (source != null) source.Stop();
        CafeAudio.CloseAll();
        if (fallback != null) fallback.Dispose();
    }

    void OnGUI()
    {
        GUILayout.Label(status);
        if (CafeAudio.IsOpen)
            GUILayout.Label(string.Format("{0:0.0} s   GamePad speaker {1} (+ toggles)", source.time, onGamePad ? "on" : "off"));
    }
}
