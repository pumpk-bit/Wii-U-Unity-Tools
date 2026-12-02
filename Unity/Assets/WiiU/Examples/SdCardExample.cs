using System;
using System.IO;
using UnityEngine;

// How to use the SD card plugin: text, images and sound from the SD card.
//
// Setup
//   1. Put the files on the SD card (the root of the card, not a folder inside "wiiu"):
//        example/hello.txt      any text
//        example/picture.png    a PNG or JPG
//        example/beep.wav       a short WAV (PCM 8/16/24/32-bit or 32-bit float)
//        example/song.wav       optional: a long WAV, streamed
//      In the editor the card is the folder <project>/SD, so the same files go in <project>/SD/example.
//   2. Add this component to any GameObject in a scene and press Play (or build for Wii U).
//      The Wii U build gets SD access from Assets/WiiU/Editor/WiiUSdCardCosPatch.cs automatically.
//
// Every step is written to the screen and to the log, so a missing file shows what went wrong.
public class SdCardExample : MonoBehaviour
{
    // Paths are relative to the root of the SD card, with '/' between folders.
    public string TextFile = "example/hello.txt";
    public string SaveFile = "example/saved.txt";
    public string ImageFile = "example/picture.png";
    public string SoundFile = "example/beep.wav";
    public string SongFile = "example/song.wav";

    string text = "";
    Texture2D picture;
    AudioSource sound;
    WavStream song;
    string status = "";

    void Start()
    {
        // ---- Step 1: mount the card ------------------------------------------------------------------------------
        // Mount() returns false when there is no card, or when the build has no SD access in cos.xml.
        // SdCard.Describe turns the FSStatus into a readable reason.
        if (!SdCard.Mount())
        {
            Show("No SD card: " + SdCard.Describe(SdCard.LastStatus));
            return;
        }
        Show("SD card mounted at " + SdCard.Root);

        // ---- Step 2: text ----------------------------------------------------------------------------------------
        // ReadAllText reads the whole file as UTF-8. Reading goes through the plugin, so pulling the card out gives
        // an IOException here instead of crashing the game: always catch it.
        try
        {
            text = SdCard.ReadAllText(TextFile);
            Show("Read " + TextFile + " (" + text.Length + " characters)");
        }
        catch (Exception e) { Show("Couldn't read " + TextFile + ": " + e.Message); }

        // Writing goes through Mono's FileStream, so it isn't protected against a pulled card. The folder must already
        // exist on the card (Wii U can't create folders through Mono), so this writes next to the file it just read.
        try
        {
            SdCard.WriteAllText(SaveFile, "Saved at " + DateTime.Now + "\n");
            Show("Wrote " + SaveFile + ": \"" + SdCard.ReadAllText(SaveFile).Trim() + "\"");
        }
        catch (Exception e) { Show("Couldn't write " + SaveFile + ": " + e.Message); }

        // ---- Step 3: an image ------------------------------------------------------------------------------------
        // LoadTexture reads a PNG or JPG into a new Texture2D. It decodes on the main thread, so a big picture
        // takes a moment: load pictures while a loading screen is up, not during gameplay.
        try
        {
            picture = SdCard.LoadTexture(ImageFile);
            Show("Loaded " + ImageFile + " (" + picture.width + "x" + picture.height + ")");
        }
        catch (Exception e) { Show("Couldn't load " + ImageFile + ": " + e.Message); }

        // ---- Step 4a: a short sound ------------------------------------------------------------------------------
        // LoadWav reads the whole WAV into an AudioClip: good for sound effects. Play it with an AudioSource as
        // with any other clip.
        sound = gameObject.AddComponent<AudioSource>();
        try
        {
            sound.clip = SdCard.LoadWav(SoundFile);
            sound.Play();
            Show("Playing " + SoundFile + " (" + sound.clip.length.ToString("F1") + " s)");
        }
        catch (Exception e) { Show("Couldn't load " + SoundFile + ": " + e.Message); }

        // ---- Step 4b: a long sound (music) -----------------------------------------------------------------------
        // A whole song loaded with LoadWav needs ~85 MB for 4 minutes of stereo, which the Wii U doesn't have.
        // WavStream plays it straight from the card, keeping about one second of it in memory.
        // Keep the WavStream until the music stops, then Dispose it (OnDestroy below) to close the file.
        if (SdCard.Exists(SongFile))
        {
            try
            {
                song = WavStream.Open(SdCard.GetPath(SongFile));
                AudioSource music = gameObject.AddComponent<AudioSource>();
                music.clip = song.Clip;
                music.loop = true;
                music.Play();
                Show("Streaming " + SongFile);
            }
            catch (Exception e) { Show("Couldn't stream " + SongFile + ": " + e.Message); }
        }
    }

    // ---- Step 5: the card can be pulled at any time -------------------------------------------------------------
    // Check() asks the card if it's still there (once a second is plenty). When it's gone, stop using files from it
    // and close them: a file left open blocks mounting the card again. Mount() works again once it's back.
    // (For a whole game, SdWatch does this per scene and calls SdCard.ForgetFiles.)
    float nextCheck;

    void Update()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + 1f;

        if (SdCard.Root != null && !SdCard.Check())
        {
            CloseFiles();
            Show("The SD card was pulled out");
        }
        else if (SdCard.Root == null && SdCard.MountCount > 0 && SdCard.Mount())
        {
            Show("The SD card is back: restart the scene to load the files again");
        }
    }

    void CloseFiles()
    {
        // Clips and textures are already in memory and keep working. Only open files (the song stream) need closing.
        if (song != null)
        {
            song.Dispose();
            song = null;
        }
    }

    void OnDestroy()
    {
        CloseFiles();
        if (picture != null) Destroy(picture);   // textures made at runtime aren't freed by a scene change
    }

    // ---- Showing the results ------------------------------------------------------------------------------------

    void Show(string line)
    {
        Debug.Log("SdCardExample: " + line);
        status += line + "\n";
    }

    void OnGUI()
    {
        GUILayout.BeginArea(new Rect(20, 20, Screen.width - 40, Screen.height - 40));
        GUILayout.Label(status);
        if (text.Length > 0)
            GUILayout.Box(text.Length > 500 ? text.Substring(0, 500) + "..." : text);
        if (picture != null)
            GUILayout.Box(picture, GUILayout.Width(256), GUILayout.Height(256));
        GUILayout.EndArea();
    }
}
