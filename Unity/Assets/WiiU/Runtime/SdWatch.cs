using UnityEngine;
using UnityEngine.SceneManagement;

// SD card hot-swap for scenes that keep reading from the card while they run (a song through CafeAudio or WavStream,
// a video through SdVideoPlayer). Such a scene asks to be watched (Watch): the card is checked once a second while
// it is loaded, and when the card is taken out the game goes back to MenuScene. Once that scene is unloaded,
// SdCard.ForgetFiles is called so the game closes everything it had open on the card.
//
// Before going into such a scene again, call EnsureCard: it mounts a card that was put back. Without one, stay in
// the menu.
//
// Set MenuScene to the scene to go back to, and LoadMenu to use the game's own loading screen.
public class SdWatch : MonoBehaviour
{
    public static string MenuScene = "MainMenu";
    const float Interval = 1f;

    // Loads MenuScene when the card is gone. The default is a plain SceneManager.LoadScene.
    public static System.Action<string> LoadMenu = s => SceneManager.LoadScene(s);

    static SdWatch instance;
    Scene watched;
    float nextCheck;
    bool leaving;

    // A card is mounted and answers, mounting one that was put back. False = no card (the reason is logged).
    public static bool EnsureCard()
    {
        if (SdCard.EnsureMounted()) return true;
        Debug.LogWarning("SdWatch: no SD card (FSStatus " + SdCard.LastStatus + ", " + SdCard.Describe(SdCard.LastStatus) + ")");
        return false;
    }

    // Watches the card while the active scene is loaded. Call it from the scene that uses the card (`owner` is one
    // of its components). Without a card at all it goes back to MenuScene now and returns false: the caller stops
    // setting up (what it loaded is freed once the scene is gone).
    public static bool Watch(Component owner)
    {
        if (owner == null) return true;
        if (instance == null)
        {
            GameObject go = new GameObject("SdWatch");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SdWatch>();
        }
        // The active scene, not the owner's: an owner in a DontDestroyOnLoad object would be in a scene that never
        // unloads, so the files would never be let go, and the next mount would close them after the unmount (a
        // system fatal).
        instance.watched = SceneManager.GetActiveScene();
        instance.nextCheck = Time.unscaledTime + Interval;
        instance.leaving = false;
        if (SdCard.Check()) return true;
        instance.Lost();
        return false;
    }

    void Update()
    {
        if (leaving || !watched.IsValid() || !watched.isLoaded) return;
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + Interval;
        if (!SdCard.Check()) Lost();
    }

    void Lost()
    {
        leaving = true;
        lostScene = watched;
        watched = default(Scene);
        Debug.LogWarning("SdWatch: the SD card is gone; going back to " + MenuScene + " (its files are let go once this scene is unloaded)");
        // Not freed yet: the scene keeps running until the next one replaces it, and its objects still use the clips
        // and textures loaded from the card (freeing them while a scene is still starting can crash). Files on the
        // card only return errors meanwhile, and the card is mounted again (which needs everything closed) only after.
        SceneManager.sceneUnloaded -= OnSceneUnloaded;
        SceneManager.sceneUnloaded += OnSceneUnloaded;
        Time.timeScale = 1f;   // in case the card was taken out on a pause menu
        // A game with a loading screen should make LoadMenu work even while a load is already in progress (the card
        // taken out during loading), or the game can get stuck there.
        LoadMenu(MenuScene);
    }

    Scene lostScene;

    void OnSceneUnloaded(Scene scene)
    {
        if (scene != lostScene && lostScene.isLoaded) return;
        SceneManager.sceneUnloaded -= OnSceneUnloaded;
        lostScene = default(Scene);
        if (SdCard.ForgetFiles != null) SdCard.ForgetFiles();
    }
}
