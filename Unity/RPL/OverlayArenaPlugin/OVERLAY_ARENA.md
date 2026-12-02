# Overlay Arena

How to use the overlay arena from a Unity for Wii U title, through this plugin and `Assets/WiiU/Debug/OverlayArena.cs`.

**Applies to:** Unity for Wii U 4.0.2 (Unity 2017.1.3p3), Cafe SDK 2.12.13, CAT-R.

## Contents

1. [Overview](#1-overview)
2. [Enabling It for a Title](#2-enabling-it-for-a-title)
3. [Using It from Unity](#3-using-it-from-unity)
4. [HOME and POWER](#4-home-and-power)
5. [Restrictions](#5-restrictions)
6. [Plugin Functions](#6-plugin-functions)
7. [Troubleshooting](#7-troubleshooting)

---

## 1. Overview

The overlay arena is an extra 448 MB of memory at address `0xA0000000` (`0xA0000000`–`0xBC000000`). The system keeps it for overlay applications, and a title can borrow it while it is in the foreground. It is separate from the title's normal MEM2 memory, so `OSGetMemBound` and the MEM heap functions don't cover it: the title manages the range itself.

A title can use it only when:

- the `overlay_arena` field in its `cos.xml` is `1`, and
- it has enabled the arena at run time.

Unity for Wii U doesn't use the arena. Its default `cos.xml` sets the field to `0`, and the player never enables it. This plugin enables it without changing the player.

Unity's own allocators don't use the arena either, so textures, meshes, audio clips and managed objects stay in Unity's heaps. The arena is for data that your code copies in and out itself. See [Restrictions](#5-restrictions).

- Enabling returns address `0xA0000000` and size `0x1C000000` (448 MB), the same every time.
- Enabling takes about 240 ms when no overlay application is running.
- The arena is new memory each time it is enabled: after a return from HOME it reads as zero.

## 2. Enabling It for a Title

### 2.1 The cos.xml Field

```xml
<overlay_arena type="hexBinary" length="4">00000001</overlay_arena>
```

Unity has no setting for this field. `Assets/WiiU/Editor/WiiUOverlayArenaCosPatch.cs` sets it after each Wii U build. Unity's own `max_size` and `max_codesize` values don't stop the arena from being enabled.

If the field is `0`, enabling fails with error `0xFFFFFFFE`, and the log shows:

```
Error: OSEnableOverlayArenaWorker overlay_arena field not set in cos.xml for application.
```

### 2.2 Packaged Builds

Unity packs `Unity-release.wumad` (and the install image) before any post-process step runs. Patching only `code/cos.xml` therefore isn't enough for an installed title, because the package keeps the old value:

```
Unity builds code/                 cos.xml has overlay_arena = 0
Unity packs Unity-release.wumad    the package contains overlay_arena = 0
PostProcessBuild runs              only code/cos.xml changes to 1
Title is installed and run         the system reads the packaged value, 0
```

`WiiUOverlayArenaCosPatch.cs` therefore does two things:

```csharp
[PostProcessBuild(1001)]    // Sets overlay_arena to 1 in code/cos.xml.
public static void OnPostprocessBuild(BuildTarget target, string installPath)

[PostProcessBuild(2000)]    // Runs last and packs the build again with createMaster.cmd.
public static void Repack(BuildTarget target, string installPath)
```

`Repack` only runs when the build has a `Unity-release.wumad`; a build that runs from `code/` already has the patch. It needs `CAFE_ROOT` set to the Cafe SDK, and writes `repack.log` in the build folder. To pack by hand, set `CAFE_ROOT` and run this in the build folder:

```bat
createMaster.cmd createDownloadImage
```

With an install image, `createMaster.cmd` ends by opening Explorer and can return exit code 1 after packing successfully, so `Repack` checks its output instead of the exit code.

## 3. Using It from Unity

### 3.1 Keep HOME Blocked While It Is in Use

The system disables the arena when the title leaves the foreground, and C# gets no warning first (see [HOME and POWER](#4-home-and-power)). The safe way is to block HOME for as long as the arena is in use:

1. Set `WiiU.Core.homeMenuEnabled = false`, then read it back. If it is still `true`, a release is already pending: don't use the arena.
2. Enable the arena with `OverlayArena.Enable()` and check the result.
3. Use it. Give the player your own way out of that part of the game, since HOME doesn't work there.
4. To finish, stop every thread and decoder that uses the arena, and forget every address in it.
5. Set `WiiU.Core.homeMenuEnabled = true`, or quit the title.

To use it again, start from step 1. If HOME was opened in between, the arena has to be enabled again and reads as zero. If it wasn't, the arena is still enabled: check `OverlayArena.IsEnabled` before enabling it again.

While HOME is blocked, the player shows the "HOME Menu Disabled" icon by itself when HOME is pressed.

### 3.2 The C# Binding

`Assets/WiiU/Debug/OverlayArena.cs`:

| Member | Use |
|---|---|
| `Available` | The plugin is loaded and the system has the arena functions. Always `false` in the Editor. |
| `Enable()` | Enables the arena, waiting up to 5 s for an overlay application to close. `true` sets `Address` and `Size`; on failure `LastError` has the system's error code. |
| `IsEnabled` | Whether it is enabled right now. Clears `Address` and `Size` when it isn't. |
| `Address`, `Size` | The arena while it is enabled, otherwise 0. |
| `Write(offset, data, index, count)` / `Read(...)` | Copy bytes in and out. `false` when the arena is off or the range doesn't fit. |

A minimal session:

```csharp
#if UNITY_WIIU && !UNITY_EDITOR
WiiU.Core.homeMenuEnabled = false;
if (!WiiU.Core.homeMenuEnabled && OverlayArena.Enable())
{
    OverlayArena.Write(0, buffer, 0, buffer.Length);
    // ...
    OverlayArena.Read(0, buffer, 0, buffer.Length);
}
WiiU.Core.homeMenuEnabled = true;    // only once nothing uses the arena any more
#endif
```

`Assets/WiiU/Examples/OverlayArenaExample.cs` is a complete, commented example.

### 3.3 Native Code

Native code can use the range directly, for example with `memcpy`.

The functions that enable the arena in a production title aren't in the SDK headers, which only declare the `Dev` versions for CAT-DEV systems. `coreinit` exports them, and this plugin looks them up at run time with `OSDynLoad_FindExport`. If the system lacks one, the title still starts and `OverlayArena.Available` is `false`. Look them up as `coreinit`, not `coreinit.rpl`.

## 4. HOME and POWER

When HOME is pressed and allowed, the system disables the arena while the title releases the foreground. The serial log shows:

```
DRC HOME Button Pressed!
TO_Master: OS_SYSTEM_MESSAGE_DATA0_RELEASE_FOREGROUND
...
*** INFO: Overlay arena enabled (Disabling)
------------------PROCESS 15 LOST FOREGROUND--------------------
```

- The title doesn't need to disable it.
- `OnApplicationPause` and `OnApplicationFocus` don't fire on the way to HOME, so **C# gets no warning before the arena goes away.**
- The player doesn't use ProcUI. It handles the foreground messages itself, so don't rely on a `ProcUIRegisterCallback` callback in a plugin.

When the title comes back:

- The arena stays disabled until the title enables it again.
- The address and size are the same as before.
- The contents read as zero, so the title has to load its data again.

The POWER Button goes through the same release, followed by the shutdown.

While HOME is blocked, pressing it is denied every time and nothing is released.

## 5. Restrictions

- **Unity assets:** Unity's texture, mesh, audio and Mono allocators don't use the arena, and copying data into a Unity object uses normal memory again. The arena suits data your own code handles, such as:
  - compressed or decoded video and audio buffers;
  - files read from the SD card into memory;
  - decompressed caches of the game's own data.
- **Hardware access:** use the arena from the CPU only. Don't give its addresses to the GPU, audio hardware or decoders.
- **Threads:** no thread may touch the arena once HOME is allowed. A thread still using it when the system disables it crashes the title.
- **POWER:** blocking HOME doesn't block the POWER Button. Don't touch the arena after a shutdown request.
- **Speed:** writing to the arena one word at a time from C# runs at roughly 150 MB/s, and checking it at roughly 250 MB/s. Filling a 16 MB block takes about 100 ms, so spread large copies over several frames or use another thread.
- **Blocking:** enabling blocks the calling thread for about 240 ms. Don't do it during time-critical play.
- **Overlay applications:** while the arena is enabled, HOME Menu applications that need overlay memory can't run. With HOME blocked, none are available anyway.
- **Undocumented functions:** the non-`Dev` functions the plugin uses aren't in the SDK documentation.

## 6. Plugin Functions

Arena (used by `OverlayArena.cs`):

| Function | Use |
|---|---|
| `int OverlayArena_HasExports()` | Bit 0: `OSEnableOverlayArena`, bit 1: `OSEnableOverlayArenaWithTimeout`, bit 2: `OSIsEnabledOverlayArena` were found. |
| `int OverlayArena_IsEnabled()` | 1 if enabled, 0 if not, -1 if the system lacks the function. |
| `int OverlayArena_Enable(plain, addr, size, error)` | 1 on success. `plain = 0` uses the timeout version, which reports errors in `*error`. `plain = 1` uses the plain call, which has no error code, waits for an overlay application to exit, and lets the system panic on a setup error. |
| `u32 OverlayArena_NowMs()` | System time in milliseconds. It keeps counting while the title is in the background. |
| `u32 OverlayArena_Fill(addr, bytes, seed)` | Writes a pattern based on each word's address. Returns the time taken in microseconds. |
| `u32 OverlayArena_Verify(addr, bytes, seed, wrong, zeros, firstAddr, firstValue)` | Checks that pattern. Returns the time taken in microseconds. |

Flight recorder (rings of frame records and log text in the arena, for saving what happened just before a crash):

| Function | Use |
|---|---|
| `int Flight_Begin(addr, frameBytes, recordBytes, logBytes)` | Sets up the rings at `addr`. Returns the number of records that fit, or 0 if the sizes can't work. |
| `void Flight_End()` | No more writes or reads. |
| `int Flight_Frame(head, headBytes, sections, sectionBytes)` | Writes one record. 0 if the arena went away or the record is too big. |
| `void Flight_Log(frame, time, type, text)` | Writes one log entry. |
| `u32 Flight_FrameCount()`, `u32 Flight_LogBytes()` | Records and log bytes written since `Flight_Begin`. |
| `int Flight_ReadFrames(first, count, dest)`, `int Flight_ReadLog(first, bytes, dest)` | Copy records or log bytes out. 0 if the arena went away or the range wraps around the ring's end (read it in two parts). |

Threads (not related to the arena; in this plugin because it is the debug plugin):

| Function | Use |
|---|---|
| `int Thread_Info()` | The calling thread: `(core << 8) \| priority`. Priority 0 is the highest, 31 the lowest. |
| `u32 Thread_Self()` | The calling thread's handle, for `Thread_PinThread`. |
| `int Thread_PinThread(thread, core, priority)` | Moves a thread to core 0–2 and sets its priority (-1 keeps either). The thread must be asleep. |
| `int Thread_Pin(core, priority)` | The same for the calling thread. Moving it is refused while it runs; the priority works. |

A Cafe thread stays on the core that created it, so a C# worker thread shares Unity's main core until another thread moves it.

## 7. Troubleshooting

| Symptom | Likely cause | What to do |
|---|---|---|
| Error `0xFFFFFFFE` and `overlay_arena field not set` | The installed package has the field at `0`. | Pack the build again and reinstall it. See [Packaged Builds](#22-packaged-builds). |
| `code/cos.xml` is right, but the error stays | An older package is installed. | Check the time of `Unity-release.wumad` and reinstall. |
| `packing again failed` in the Unity Console | `createMaster.cmd` failed, or `CAFE_ROOT` isn't set. | Read `repack.log` in the build folder. |
| Error `0xFFFFFFFC` | An overlay application didn't exit in time. | Try again later. |
| `homeMenuEnabled` stays `true` after setting it to `false` | A release is pending. | Don't use the arena. Let the release happen and try again later. |
| A hang while enabling | The plain call waits for an overlay application that doesn't exit. | Use the timeout version (`plain = 0`, the default in `OverlayArena.cs`). |
| A crash while reading or writing | The arena is disabled, or the address is out of range. | Check `OverlayArena.IsEnabled` and the address. The log's last `PLUGIN: OverlayArena` line shows the last call. |

The error codes are listed in `cafe/os/OSMemory.h` in the Cafe SDK. `0xFFFFFFFE` isn't in the header; it is what the system returns when the `cos.xml` field is missing.

