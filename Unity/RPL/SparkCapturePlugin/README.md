# SparkCapturePlugin

Captures a Unity frame for SPARK (the Cafe SDK's GPU debugger) on a CAT-R. Click the GamePad's **left stick (L3)**, and the next frame is written as a `.4mp` file to the PC over PCFS. Open it in SPARK's file view (`system\bin\win64\Spark.exe` in the Cafe SDK) to see every draw call, shader, texture and render target in that frame.

## Why this works

- Unity for Wii U 4.0.2's **release** libraries, which Development builds link, contain gx2spark and call `GX2DebugCaptureInit` at startup. The master libraries don't, so master builds can't capture.
- gx2.rpl only accepts the capture library on a CAT-DEV. On a CAT-R it needs a patched gx2.rpl that removes that check. Without it, Unity logs `Capture not supported in production mode`.
- So the only missing piece is something that asks for a capture. This plugin calls `GX2DebugCaptureFrame(path)` on Unity's render thread.

## Triggering

`Assets/WiiU/Debug/SparkCapture.cs` reads **L3** through Unity's GamePad API and calls `SparkCapture_Request()`. The serial log shows:

1. `PLUGIN: SparkCapture request N`
2. `PLUGIN: SparkCapture N at … -> /cygdrive/%SAVE_EMU_DIR/spark/<scene>_NNN.4mp`, once the render thread starts it.

The plugin also has `SparkCapture_Poll()`, which fires when the system's TV Remote Menu opens (`VPADGetTVMenuStatus`; apps never get the TV button itself). `SparkCapture.cs` doesn't use it.

## Setup

1. Build: `.\build.ps1 -InstallTo <your Unity project>` copies the RPL into its `Assets\Plugins\WiiU`, with a Wii U-only `.meta` if it has none. Without `-InstallTo` it only builds. GHS_ROOT and CAFE_ROOT must be set.
2. C#: copy `Assets/WiiU/Debug/SparkCapture.cs` into the project. It starts itself in Development builds. `Assets/WiiU/Examples/SparkCaptureExample.cs` shows how to use it.
3. Make a **Development** build.
4. Create the folder `data\save\spark` in your PCFS root. gx2spark doesn't create it, and a missing folder makes GX2 retry the open every frame.
5. PCFS must be mounted on the console, with the PCFS server running on the PC.

Captures go through PCFS wherever the title was loaded from, so it can run from PCFS or be installed. Don't launch an installed title from System Config Tool: it suspends the network, and PCFS goes with it.

## Plugin functions

| Function | Use |
|---|---|
| `int SparkCapture_Poll()` | Once per frame, main thread. Checks the TV menu; 1 = a new request. |
| `void SparkCapture_Request()` | Capture the next frame. |
| `void *SparkCapture_GetEvent()` | For `GL.IssuePluginEvent`, every frame. Starts pending captures on the render thread. |
| `void SparkCapture_SetPrefix(string)` | File name prefix (letters, digits, `_`, `-`; max 31). C# uses the scene name. |
| `int SparkCapture_Count()` / `SparkCapture_Pending()` | Captures started / waiting. |

Numbers restart at 001 each run, so a new run overwrites older captures with the same scene name. Move the files you want to keep.

## Expect

- **A long stall:** the game stops while the frame is written. A capture is tens of MB, and a busy scene can pass 100 MB, which takes minutes over Wi-Fi PCFS. The game then carries on normally.
- **Only file view:** SPARK's Analyze, replay and live Capture need a MION bridge and HIO, which the CAT-R doesn't have.
- **No stdio:** the plugin builds file names by hand. The player's C stdio goes to MULTI host I/O, which isn't there.
