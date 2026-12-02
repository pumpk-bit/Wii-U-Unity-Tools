using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if UNITY_WIIU && !UNITY_EDITOR
using WiiU = UnityEngine.WiiU;
#endif

// Controls demo: how to read every Wii U controller directly, without Unity's "Horizontal" / "Vertical" axes.
//
// Add this component to an empty GameObject in an empty scene and press Play (or build for Wii U). Every press,
// release, stick movement and touch is written to the log and to the screen. Three UI buttons show that Unity's UI
// still works: touch or click them, or move between them with the D-pad / stick and press A.
//
// ---- Why not Input.GetAxis("Horizontal")? ----------------------------------------------------------------------------
// Unity's InputManager axes look simple, but on the Wii U they hide what you're actually reading
// (Unity manual, Platform-specific > WiiU > Input):
//   - The default "Horizontal" axis reads the arrow keys AND every joystick at once. On the Wii U "Joystick 1" is a
//     Wii Remote's Nunchuk stick, "Joystick 2" is the GamePad and "Joystick 3" onwards are Pro Controllers, so you
//     can't tell who moved, and two controllers fight over one value.
//   - It's smoothed (Gravity / Sensitivity), so it lags and drifts back to 0 slowly. GetAxisRaw is better but still mixed.
//   - KeyCode.JoystickButtonN numbers aren't the PC's: the Wii U numbers the GamePad's buttons B, A, Y, X, ZL, ZR,
//     -, +, D-pad... (Unity manual), so code written against an Xbox pad's numbers presses the wrong buttons.
//   - Pro and Classic Controllers arrive with their buttons remapped, and some (Down, Left, Right, Home, the stick
//     clicks) never arrive at all.
//   - Settings live in ProjectSettings/InputManager.asset, not in your code, so they get lost between projects.
// Instead, read each device's state yourself, once per frame:
//   GamePad              WiiU.GamePad.access.state                buttons, sticks, touch, motion
//   Wii Remote / Nunchuk WiiU.Remote.Access(channel).state        channels 0-3
//   Pro / Classic        WiiPad (RPL/PadPlugin)                    the buttons as the hardware gives them
//   Keyboard / mouse     Input.GetKey(KeyCode.X), Input.mousePosition (the editor and PC)
// The states are structs, so reading them every frame allocates nothing (Unity manual: Controllers Input).
public class ControlsDemo : MonoBehaviour
{
    [Tooltip("Sticks closer to the centre than this count as centred (they rarely rest at exactly 0).")]
    public float DeadZone = 0.5f;

    const int ShownLines = 24;
    readonly List<string> lines = new List<string>();
    Button[] buttons;

    void Start()
    {
        Log("Controls demo: press buttons, move sticks, touch the GamePad, use the UI buttons.");
        BuildUi();
    }

    void Update()
    {
        ReadKeyboardAndMouse();
#if UNITY_WIIU && !UNITY_EDITOR
        ReadGamePad();
        ReadGamePadTouch();
        for (int channel = 0; channel < 4; channel++) ReadRemote(channel);
#endif
        ReadProAndClassic();
        NavigateUi();
    }

    // =================================================================================================================
    // 1. Keyboard and mouse (the editor, PC builds)
    // =================================================================================================================
    // Ask for the exact key. Arrow keys AND WASD here, because you decide, not an InputManager entry.
    static readonly KeyCode[] Keys =
    {
        KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.LeftArrow, KeyCode.RightArrow,
        KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D, KeyCode.Space, KeyCode.Return, KeyCode.Escape,
    };

    void ReadKeyboardAndMouse()
    {
        foreach (KeyCode key in Keys)
        {
            if (Input.GetKeyDown(key)) Log("Keyboard   down " + key);
            if (Input.GetKeyUp(key)) Log("Keyboard   up   " + key);
        }
        // A movement direction from raw keys: -1, 0 or 1 on each axis, no smoothing, no InputManager.
        Vector2 move = Vector2.zero;
        if (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A)) move.x -= 1f;
        if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D)) move.x += 1f;
        if (Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S)) move.y -= 1f;
        if (Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W)) move.y += 1f;
        keyboardMove = move;

        // The mouse is the touch screen's stand-in in the editor. Positions are pixels, (0, 0) = bottom left.
        if (Input.GetMouseButtonDown(0)) Log(string.Format("Mouse      down at ({0:0}, {1:0})", Input.mousePosition.x, Input.mousePosition.y));
        if (Input.GetMouseButtonUp(0)) Log(string.Format("Mouse      up   at ({0:0}, {1:0})", Input.mousePosition.x, Input.mousePosition.y));
    }

    Vector2 keyboardMove;

#if UNITY_WIIU && !UNITY_EDITOR
    // =================================================================================================================
    // 2. The GamePad
    // =================================================================================================================
    static readonly WiiU.GamePadButton[] PadButtons = (WiiU.GamePadButton[])Enum.GetValues(typeof(WiiU.GamePadButton));
    WiiU.GamePadError? lastPadError;   // null = not seen yet
    Vector2 lastLeft, lastRight;

    void ReadGamePad()
    {
        // ---- Step 1: read the state once ----------------------------------------------------------------------------
        WiiU.GamePadState pad = WiiU.GamePad.access.state;

        // ---- Step 2: is it there? -------------------------------------------------------------------------------
        // None = connected and read. NoController / NoData = turned off, out of range, or no new data this frame.
        if (pad.gamePadErr != lastPadError)
        {
            lastPadError = pad.gamePadErr;
            Log("GamePad    " + (pad.gamePadErr == WiiU.GamePadError.None ? "connected" : pad.gamePadErr.ToString()));
        }
        if (pad.gamePadErr != WiiU.GamePadError.None) return;

        // ---- Step 3: buttons ---------------------------------------------------------------------------------------
        // IsTriggered = went down this frame, IsReleased = came up this frame, IsPressed = held.
        // pad.hold / pad.trig / pad.release are the same thing as raw bit masks (one bit per GamePadButton).
        foreach (WiiU.GamePadButton button in PadButtons)
        {
            if (pad.IsTriggered(button)) Log(string.Format("GamePad    down {0}   (hold bits 0x{1:X8})", button, pad.hold));
            if (pad.IsReleased(button)) Log("GamePad    up   " + button);
        }

        // ---- Step 4: sticks ----------------------------------------------------------------------------------------
        // -1..1 on each axis, up is +y. Logged when a stick crosses the dead zone, so the log doesn't flood.
        LogStick("GamePad    left stick", pad.lStick, ref lastLeft);
        LogStick("GamePad    right stick", pad.rStick, ref lastRight);

        // ---- Step 5: motion and the rest -------------------------------------------------------------------------
        // Shown live in OnGUI: acc (g), gyro (rotations per second), angle (rotations), plus the battery level.
        padAcc = pad.acc;
        padGyro = pad.gyro;
        padAngle = pad.angle;
        padBattery = pad.batteryLevel;
    }

    Vector3 padAcc, padGyro, padAngle;
    int padBattery;

    // =================================================================================================================
    // 3. The GamePad touch screen
    // =================================================================================================================
    // pad.touch: x, y already calibrated to 1280 x 720 (top left = 0, 0; y goes down), touch = 1 while touched, and
    // validity = Valid or InvalidX / InvalidY / InvalidXY. Keep the last valid value of an axis that reads invalid.
    const float TouchWidth = 1280f, TouchHeight = 720f;
    const float TapSlop = 30f;   // touch units a finger may move and still count as a tap
    bool touching;
    Vector2 touchRaw, touchDownRaw;
    bool touchMoved;

    void ReadGamePadTouch()
    {
        WiiU.GamePadState pad = WiiU.GamePad.access.state;
        if (pad.gamePadErr != WiiU.GamePadError.None) return;
        WiiU.GamePadTouch touch = pad.touch;
        bool down = touch.touch != 0;

        if (down)
        {
            if (touch.validity != WiiU.TouchValidity.InvalidX && touch.validity != WiiU.TouchValidity.InvalidXY) touchRaw.x = touch.x;
            if (touch.validity != WiiU.TouchValidity.InvalidY && touch.validity != WiiU.TouchValidity.InvalidXY) touchRaw.y = touch.y;
        }

        if (down && !touching)
        {
            touchDownRaw = touchRaw;
            touchMoved = false;
            Log(string.Format("Touch      down at ({0:0}, {1:0}) = screen ({2:0}, {3:0}){4}",
                touchRaw.x, touchRaw.y, ToScreen(touchRaw).x, ToScreen(touchRaw).y,
                touch.validity == WiiU.TouchValidity.Valid ? "" : "  [" + touch.validity + "]"));
        }
        else if (down && !touchMoved && (touchRaw - touchDownRaw).magnitude > TapSlop)
        {
            touchMoved = true;
            Log("Touch      dragging");
        }
        else if (!down && touching)
        {
            // A tap = let go without moving far: what menus should act on, so a drag doesn't also press.
            Log(string.Format("Touch      up   at ({0:0}, {1:0}){2}", touchRaw.x, touchRaw.y, touchMoved ? "" : "  -> tap"));
        }
        touching = down;
    }

    // 1280 x 720 touch space -> Unity screen pixels (0, 0 = bottom left). The GamePad screen is 16:9 like the TV, so
    // when the GamePad shows the TV picture a touch lands on the same spot of the TV image.
    static Vector2 ToScreen(Vector2 raw)
    {
        return new Vector2(raw.x / TouchWidth * Screen.width, (1f - raw.y / TouchHeight) * Screen.height);
    }

    // =================================================================================================================
    // 4. Wii Remotes (+ Nunchuk) on channels 0-3
    // =================================================================================================================
    static readonly WiiU.RemoteButton[] RemoteButtons = (WiiU.RemoteButton[])Enum.GetValues(typeof(WiiU.RemoteButton));
    readonly WiiU.RemoteError?[] lastRemoteError = new WiiU.RemoteError?[4];
    readonly WiiU.RemoteDevType?[] lastRemoteType = new WiiU.RemoteDevType?[4];
    readonly Vector2[] lastNunchuk = new Vector2[4];
    static readonly string[] RemoteNames = { "Remote 1   ", "Remote 2   ", "Remote 3   ", "Remote 4   " };

    void ReadRemote(int channel)
    {
        // ---- Step 1: read the state once ----------------------------------------------------------------------------
        WiiU.RemoteState remote = WiiU.Remote.Access(channel).state;
        string who = RemoteNames[channel];

        // ---- Step 2: what's connected? -------------------------------------------------------------------------
        // devType says which extension is plugged in (Core = a Wii Remote alone). It also decides which of
        // remote.nunchuk / .classic / .pro is valid: they share the same memory.
        if (remote.err != lastRemoteError[channel] || remote.devType != lastRemoteType[channel])
        {
            lastRemoteError[channel] = remote.err;
            lastRemoteType[channel] = remote.devType;
            Log(who + (remote.err == WiiU.RemoteError.None ? "connected: " + remote.devType : remote.err.ToString()));
        }
        if (remote.err != WiiU.RemoteError.None) return;

        // ---- Step 3: the Wii Remote's buttons (and the Nunchuk's C / Z) ----------------------------------------------
        // A Pro Controller also reports here, as a Wii Remote: skip it and read it through WiiPad (section 5).
        if (remote.devType == WiiU.RemoteDevType.ProController) return;
        foreach (WiiU.RemoteButton button in RemoteButtons)
        {
            if (remote.IsTriggered(button)) Log(who + "down " + button);
            if (remote.IsReleased(button)) Log(who + "up   " + button);
        }

        // ---- Step 4: the Nunchuk stick ------------------------------------------------------------------------------
        if (remote.devType == WiiU.RemoteDevType.Nunchuk || remote.devType == WiiU.RemoteDevType.MotionPlusNunchuk)
            LogStick(who + "Nunchuk stick", remote.nunchuk.stick, ref lastNunchuk[channel]);

        // ---- Step 5: pointing at the screen ------------------------------------------------------------------------
        // remote.pos is where the Wii Remote points (-1..1, needs the sensor bar); dpdValidFG > 0 while it sees it.
        if (channel == 0) remotePointer = remote.dpdValidFG > 0 ? (Vector2?)remote.pos : null;
    }

    Vector2? remotePointer;
#endif

    // =================================================================================================================
    // 5. Pro Controllers and Classic Controllers, through PadPlugin (WiiPad)
    // =================================================================================================================
    // Unity's remote.pro / remote.classic hand out remapped bits (A arrives as Home, R as Up...) and drop Down, Left,
    // Right, Home and the stick clicks. WiiPad reads the controller directly. In the editor it reads nothing.
    static readonly WiiPad.Button[] ProButtons = (WiiPad.Button[])Enum.GetValues(typeof(WiiPad.Button));
    readonly WiiPad.Device[] lastKind = new WiiPad.Device[WiiPad.Channels];
    readonly Vector2[] lastProLeft = new Vector2[WiiPad.Channels], lastProRight = new Vector2[WiiPad.Channels];
    static readonly string[] ProNames = { "Pro/Cl 1   ", "Pro/Cl 2   ", "Pro/Cl 3   ", "Pro/Cl 4   " };

    void ReadProAndClassic()
    {
        if (!WiiPad.Available) return;
        for (int channel = 0; channel < WiiPad.Channels; channel++)
        {
            string who = ProNames[channel];
            WiiPad.Device kind = WiiPad.Kind(channel);
            if (kind != lastKind[channel])
            {
                lastKind[channel] = kind;
                Log(who + (kind == WiiPad.Device.None ? "disconnected" : "connected: " + kind));
            }
            if (kind == WiiPad.Device.None) continue;

            foreach (WiiPad.Button button in ProButtons)
            {
                if (WiiPad.IsTriggered(channel, button)) Log(string.Format("{0}down {1}   (hold bits 0x{2:X8})", who, button, WiiPad.Hold(channel)));
                if (WiiPad.IsReleased(channel, button)) Log(who + "up   " + button);
            }
            LogStick(who + "left stick", WiiPad.LeftStick(channel), ref lastProLeft[channel]);
            LogStick(who + "right stick", WiiPad.RightStick(channel), ref lastProRight[channel]);
        }
    }

    // Logs a stick when it moves into or out of a direction (past DeadZone). Runs every frame for every stick, so
    // the comparison works on numbers and only a logged change builds a string.
    void LogStick(string who, Vector2 stick, ref Vector2 last)
    {
        int now = Direction(stick), before = Direction(last);
        if (now != before)
            Log(string.Format("{0} {1}  ({2:0.00}, {3:0.00})", who, DirectionNames[now], stick.x, stick.y));
        last = stick;
    }

    // Bits: 1 up, 2 down, 4 left, 8 right.
    int Direction(Vector2 v)
    {
        int d = 0;
        if (v.y > DeadZone) d |= 1;
        if (v.y < -DeadZone) d |= 2;
        if (v.x < -DeadZone) d |= 4;
        if (v.x > DeadZone) d |= 8;
        return d;
    }

    static readonly string[] DirectionNames = MakeDirectionNames();

    static string[] MakeDirectionNames()
    {
        string[] names = new string[16];
        for (int i = 0; i < names.Length; i++)
        {
            string d = "";
            if ((i & 1) != 0) d += "up ";
            if ((i & 2) != 0) d += "down ";
            if ((i & 4) != 0) d += "left ";
            if ((i & 8) != 0) d += "right ";
            names[i] = d.Length > 0 ? d.Trim() : "centre";
        }
        return names;
    }

    // =================================================================================================================
    // 6. Unity UI buttons
    // =================================================================================================================
    // Touching / clicking a button is handled by Unity's EventSystem: the Button's onClick runs, nothing else to do.
    // Moving between buttons with a controller normally also goes through the EventSystem, which reads the
    // "Horizontal" / "Vertical" / "Submit" axes. Here that's switched off (sendNavigationEvents = false) and done from
    // the raw input above: D-pad / stick / arrow keys move, A / Enter presses.
    void BuildUi()
    {
        // An EventSystem is needed for any UI input. StandaloneInputModule handles the mouse / touch pointer.
        // It still looks up the Horizontal / Vertical / Submit / Cancel axes by name every frame, so leave them in
        // the InputManager (deleting them gives an error each frame), even though nothing here uses them.
        EventSystem events = FindObjectOfType<EventSystem>();
        if (events == null)
        {
            GameObject go = new GameObject("EventSystem");
            events = go.AddComponent<EventSystem>();
            go.AddComponent<StandaloneInputModule>();
        }
        events.sendNavigationEvents = false;

        if (Camera.main == null)
        {
            Camera cam = new GameObject("Camera").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.08f, 0.12f);
            cam.tag = "MainCamera";
        }

        Canvas canvas = new GameObject("Canvas").AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        CanvasScaler scaler = canvas.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 720);
        canvas.gameObject.AddComponent<GraphicRaycaster>();   // lets the pointer hit the buttons

        string[] names = { "Button 1", "Button 2", "Button 3" };
        buttons = new Button[names.Length];
        for (int i = 0; i < names.Length; i++)
            buttons[i] = MakeButton(canvas.transform, names[i], new Vector2(-180f, 120f - i * 90f));

        // Up / down between the buttons, wrapping around. Unity's automatic navigation would work too.
        for (int i = 0; i < buttons.Length; i++)
        {
            Navigation nav = new Navigation();
            nav.mode = Navigation.Mode.Explicit;
            nav.selectOnUp = buttons[(i + buttons.Length - 1) % buttons.Length];
            nav.selectOnDown = buttons[(i + 1) % buttons.Length];
            buttons[i].navigation = nav;
        }
        events.SetSelectedGameObject(buttons[0].gameObject);
    }

    Button MakeButton(Transform parent, string label, Vector2 position)
    {
        GameObject go = new GameObject(label);
        go.transform.SetParent(parent, false);
        RectTransform rect = go.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(1f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(260f, 70f);
        Image image = go.AddComponent<Image>();
        Button button = go.AddComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = button.colors;
        colors.highlightedColor = new Color(1f, 0.85f, 0.3f);   // the selected button
        button.colors = colors;

        Text text = new GameObject("Text").AddComponent<Text>();
        text.transform.SetParent(go.transform, false);
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.sizeDelta = Vector2.zero;
        text.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        text.fontSize = 28;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.black;
        text.text = label;

        // The click itself: the same for touch, mouse and the A button below.
        button.onClick.AddListener(() => Log("UI         " + label + " clicked"));
        return button;
    }

    bool wasUp, wasDown;

    void NavigateUi()
    {
        EventSystem events = EventSystem.current;
        if (events == null || buttons == null) return;
        GameObject selected = events.currentSelectedGameObject;
        if (selected == null) { events.SetSelectedGameObject(buttons[0].gameObject); return; }

        // Directions from every source, as one "held" value; act on the frame it starts (no auto-repeat here).
        Vector2 dir = keyboardMove;
        bool confirm = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space);
#if UNITY_WIIU && !UNITY_EDITOR
        WiiU.GamePadState pad = WiiU.GamePad.access.state;
        if (pad.gamePadErr == WiiU.GamePadError.None)
        {
            if (pad.IsPressed(WiiU.GamePadButton.Up) || pad.lStick.y > DeadZone) dir.y = 1f;
            if (pad.IsPressed(WiiU.GamePadButton.Down) || pad.lStick.y < -DeadZone) dir.y = -1f;
            if (pad.IsTriggered(WiiU.GamePadButton.A)) confirm = true;
        }
#endif
        if (WiiPad.AnyPressed(WiiPad.Button.Up) || WiiPad.AnyLeftStick().y > DeadZone) dir.y = 1f;
        if (WiiPad.AnyPressed(WiiPad.Button.Down) || WiiPad.AnyLeftStick().y < -DeadZone) dir.y = -1f;
        if (WiiPad.AnyTriggered(WiiPad.Button.A)) confirm = true;

        bool up = dir.y > 0f, down = dir.y < 0f;
        Selectable current = selected.GetComponent<Selectable>();
        if (current != null)
        {
            Selectable next = null;
            if (up && !wasUp) next = current.FindSelectableOnUp();
            if (down && !wasDown) next = current.FindSelectableOnDown();
            if (next != null) events.SetSelectedGameObject(next.gameObject);
        }
        wasUp = up;
        wasDown = down;

        // "Submit" without the Submit axis: send the selected button the same event the EventSystem would.
        if (confirm)
            ExecuteEvents.Execute(events.currentSelectedGameObject, new BaseEventData(events), ExecuteEvents.submitHandler);
    }

    // =================================================================================================================
    // Showing it
    // =================================================================================================================
    void Log(string line)
    {
        Debug.Log("ControlsDemo: " + line);
        lines.Add(string.Format("{0,6}  {1}", Time.frameCount, line));
        if (lines.Count > ShownLines) lines.RemoveAt(0);
    }

    GUIStyle style;

    void OnGUI()
    {
        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label);
            style.fontSize = Mathf.Max(12, Screen.height / 42);
            style.normal.textColor = Color.white;
        }
        float h = style.fontSize * 1.3f;
        float y = 10f;
#if UNITY_WIIU && !UNITY_EDITOR
        GUI.Label(new Rect(20, y, Screen.width, h), string.Format(
            "GamePad acc ({0:0.00}, {1:0.00}, {2:0.00})  gyro ({3:0.00}, {4:0.00}, {5:0.00})  angle ({6:0.00}, {7:0.00}, {8:0.00})  battery {9}",
            padAcc.x, padAcc.y, padAcc.z, padGyro.x, padGyro.y, padGyro.z, padAngle.x, padAngle.y, padAngle.z, padBattery), style);
        y += h;
        GUI.Label(new Rect(20, y, Screen.width, h), remotePointer.HasValue
            ? string.Format("Wii Remote 1 points at ({0:0.00}, {1:0.00})", remotePointer.Value.x, remotePointer.Value.y)
            : "Wii Remote 1 pointer: not on the screen", style);
        y += h;
#endif
        y += h * 0.5f;
        for (int i = 0; i < lines.Count; i++, y += h)
            GUI.Label(new Rect(20, y, Screen.width * 0.6f, h), lines[i], style);
    }
}
