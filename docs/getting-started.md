# Getting started

## What you need

The app runs on 64-bit Windows 10 or 11 and needs nothing installed. These are used when available:

| | Used for |
|---|---|
| Nintendo Cafe SDK (`CAFE_ROOT`) | Make Image, the default meta files, normal manuals |
| ffmpeg (on `PATH`, e.g. `winget install Gyan.FFmpeg`) | pictures, boot sounds and movies, manual music and videos |
| Microsoft Edge or Chrome | the manual preview |
| CafeSDKDeluxe's `cdecrypt.exe` and `cnuspacker.exe`, and the Wii U common key | retail images |

No keys are included in the app or this repository.

The first time the app starts, it asks for the Cafe SDK, CafeSDKDeluxe and the common key in one window. All three can be set later on the Settings page.

## Choosing a build

1. Choose the Unity game's folder (the one with `Assets` and `ProjectSettings`).
2. The app looks for its `Builds` folder. If there is none, it asks where the builds are.
3. Every Wii U build in it is listed. A build is complete when it has `code/app.xml`, `code/cos.xml`, the `.rpx` that `cos.xml` names, `meta/meta.xml` and the game's data in `content/Data`. Incomplete builds show what is missing and can't be opened.
4. Open a build. The last one used is already selected, so Enter opens it again.

**Change build…** in the main window switches to another one.

## The pages

| Page | Does | Changes the build |
|---|---|---|
| Overview | The build at a glance, with warnings | No |
| [Build Settings](build-settings.md) | Title ID, names, region, save data, ratings, `cos.xml` | Yes |
| [Make Image](make-image.md) | Installable images for devkits and retail consoles | Yes |
| [Icon, Boot Sound, Boot Logo, Boot Movie](meta-files.md) | The files the Wii U Menu shows | Yes |
| [Wii U Manual](manual.md) | The e-manual | Yes |
| [Profiling Tools](profiling.md) | Connects the Unity Profiler to a Wii U | No |
| [Logging](logging.md) | The console's log over USB or the network | No |
| Help | Explains every page, with a search box | No |
| Settings | Folders, programs, the common key, the look | No |

Every page that changes the build keeps the previous files: XML files in the build's `_XmlBackup` folder, meta files in `_MetaBackup`. Make a new image after a change.

## Overview

Shows the build's icon, title, type, version, date and size, its boot images, and whether the icon, boot images, boot logo, boot sound, boot movie and manual are present. An item is marked **Check** when:

- a picture has the wrong size, or the boot sound is too long;
- a meta file is still the Cafe SDK's placeholder, which Unity copies into every build;
- the build still has Unity's default title ID (`0005000011000000`), which every Unity game shares, so one replaces another on the console;
- the Unity project's title ID, group ID or save sizes differ from the build's.

## Settings

Nothing here changes the build. Settings can't be changed while an image is being made or the profiler is running.

- **Folders**: manuals and profiler recordings go to `%APPDATA%\WiiU-Unity-Tools` unless you choose another folder. When you change it, the app offers to copy the old folder's contents; the originals stay where they are.
- **Programs**: the Cafe SDK, ffmpeg and the browser for the manual preview. **Automatic** finds them by itself. Each line shows what was found.
- **Retail images**: CafeSDKDeluxe's folder (otherwise the game's own `CafeSDKDeluxe` folder) and the Wii U common key. The key is checked when entered, stored encrypted for your Windows account (DPAPI) and never shown. Without it, `WIIU_COMMON_KEY` is used.
- **Look**: System, Light or Dark. The app restarts to apply it.

The app's settings are in `%APPDATA%\WiiU-Unity-Tools\settings.json`, its temporary files in `%TEMP%\WiiU-Unity-Tools`.
