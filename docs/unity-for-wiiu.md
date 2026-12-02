# Unity for Wii U

How to set up Unity for Wii U, which version to choose, and how to get a game running well on the console.

**Unity for Wii U** is the platform extension that lets Unity build for the Wii U, with support for the GamePad, Wii Remotes and other Wii U features. For Unity itself, see the [official introduction](https://learn.unity.com/tutorial/what-is-unity).

## 1. Choosing a version

This guide covers the two main versions:

| Unity for Wii U | Unity Editor |
|---|---|
| 4.0.2 | 2017.1.3p3 |
| 4.0.1 | 2017.1.2p3 |

They're similar, but differ in hardware support and stability. Pick one at the start and keep it: moving a project between them is hard.

| | 4.0.2 | 4.0.1 |
|---|---|---|
| GPU skinning | Works | Unstable, can crash |
| GamePad audio (GCADPCM clips) | Yes | No |
| Unity Profiler on the console | Yes, through [Profiling Tools](profiling.md) | No |
| Stability | Opening a 4.0.1 project can fail, and the Editor can be unstable with migrated projects | Considered more stable by the community, and better known |

For a new project, 4.0.2 is the better choice if you need GPU skinning, GamePad audio or the profiler.

### Known issues in both versions

| Feature | Issue | Fix |
|---|---|---|
| Cubemaps | Broken or unreliable | |
| Game icon | The build may keep the default DUMMY icon | The app's [Icon page](meta-files.md#icon) |
| Pro Controller, Classic Controller | Buttons are remapped, and some never arrive | `WiiPad` in the [Unity plugins](../Unity/RPL/README.md) |
| GamePad audio for clips loaded at run time | Only GCADPCM clips reach the GamePad | `CafeAudio` in the [Unity plugins](../Unity/RPL/README.md) |
| Cemu | Some games work, some only partly | |

A Unity game has roughly **700–800 MB** of RAM to use on either version.

## 2. Requirements

| Requirement | |
|---|---|
| Cafe SDK | Nintendo's Wii U SDK, 2.12.13 or newer |
| Green Hills MULTI (GHS) | The compiler for Wii U builds, 5.3.27 or newer, with its license key |
| Unity Editor | The version that matches your Unity for Wii U |
| Unity for Wii U | The Wii U platform installer |
| Unity Pro | A license with the Wii U platform |
| Windows PC | |
| Wii U | A devkit (CAT-DEV or CAT-R), or a retail console with custom firmware |

## 3. Installing

1. **Install the Unity Editor** (2017.1.3p3 or 2017.1.2p3). Start it once and make a new project to check that it works.
2. **Install Wii U support:** run `UnityforWiiU-X.X.X-WiiUSupport.exe` and check that it finishes without errors.
3. **Set the environment variables** (Start menu > *Edit the system environment variables* > **Environment Variables**):

   | Variable | Value |
   |---|---|
   | `CAFE_ROOT` | the Cafe SDK folder |
   | `GHS_ROOT` | the Green Hills MULTI folder |

4. **Activate GHS:** start the GHS software once so its license is active. Builds need it.
5. **Switch to Wii U:** start Unity, open **File > Build Settings**, select **Wii U** and click **Switch Platform**. If Wii U isn't listed, check that the support package matches your Editor version, that it installed without errors, and that your license includes Wii U.
6. **Test:** make a simple scene and build it for Wii U. If the build fails, check the Console window, `CAFE_ROOT` and `GHS_ROOT`, and that the Editor and Wii U support versions match. Restart Unity after changing environment variables.

## 4. Performance

The Wii U's CPU is usually the bottleneck: many objects, draw calls, physics and skinned meshes add up quickly. The GPU handles fairly complex scenes, but resolution, overdraw and memory bandwidth still count.

- **Draw calls:** share materials, combine static meshes, use texture atlases and static batching, and remove renderers you don't need.
- **Occlusion culling** costs CPU time too: keep it light, or turn it off if it doesn't pay for itself.
- **Graphics Jobs** (Player Settings) can spread rendering work over more CPU threads. Measure on the console.
- **Skinning:** on 4.0.2, GPU skinning works; check its speed and stability on the console. On 4.0.1, leave it off and keep skinned meshes simple, since they're skinned on the CPU.
- **Shadows and particles** cost a lot. Prefer baked lighting and few particles. [Shadows on the Wii U](../Unity/RPL/GpuTimerPlugin/SHADOWS.md) compares Unity's shadow settings with a cheaper custom shadow map.
- Aim for a steady frame rate rather than the most detail.

To measure:

- the Unity Profiler, through [Profiling Tools](profiling.md) (4.0.2);
- `CpuStats` and `GpuTimer` in the [Unity plugins](../Unity/RPL/README.md);
- [Papaya HUD](https://github.com/dkosmari/Papaya-HUD) on a console running Aroma, which shows CPU, GPU and frame rate (it costs some frame rate itself).

## 5. Building and installing

### Build settings

| Setting | Value |
|---|---|
| Debug Level | Master (with or without network) |
| Build Output | Unpacked |
| Boot Mode | NAND |

Use Master for testing and release builds. Use a Development build only for profiling.

### On a devkit

1. Make an image with Unity's `createMaster.cmd` or the app's [Make Image](make-image.md) (Devkit).
2. Copy it to the SD card's `install` folder and put the card in the Wii U.
3. Install it with **System Config Tool**, then start the game.

### On a retail console

Needs custom firmware with signature patches.

1. Make a **Retail** image with the app's [Make Image](make-image.md).
2. Copy it to the SD card's `install` folder and put the card in the Wii U.
3. Install it with a title installer such as WUP Installer GX2, then start the game.

## 6. Problems

| Problem | Fix |
|---|---|
| The Editor crashes when you press Play | Close the Profiler window in the Editor: the UI can make it read a null pointer and crash. |
