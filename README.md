# WiiU-Unity-Tools

Tools for making Wii U games with Unity for Wii U.

## What you need

| | Needed for |
|---|---|
| 64-bit Windows 10 or 11 | The app. Nothing else needs to be installed to run it. |
| [Unity for Wii U](docs/unity-for-wiiu.md) 4.0.2 or 4.0.1 | Making the builds the app works with. The Unity Profiler and the plugins are made for 4.0.2. |
| Nintendo Cafe SDK (`CAFE_ROOT`) | Make Image, the default icon and boot files, normal manuals |
| ffmpeg (on `PATH`, e.g. `winget install Gyan.FFmpeg`) | Pictures, boot sounds and movies, manual music and videos |
| Microsoft Edge or Chrome | The manual preview |
| CafeSDKDeluxe and the Wii U common key | Images for retail consoles |
| A Wii U devkit, or a retail console with a title installer | Running the game |

Only Windows is required; the rest is needed only for the features next to it. No keys are included.

## What's included

- **The app** (`App`): a Windows app for a Unity game's Wii U builds. It edits the title settings, icon, boot sound, boot logo and movie, and e-manual; makes installable images for devkits and retail consoles; connects the Unity Profiler to a Wii U; and shows the console's log. Its layout follows the CAT-R desktop tools.
- **Unity plugins** (`Unity`): native Wii U plugins with C# bindings and examples, for SD card files, video and music, GamePad audio, Pro and Classic Controllers, CPU and GPU timing, the overlay arena and SPARK captures. See [Unity/RPL/README.md](Unity/RPL/README.md).
- **Guides** (`docs`), listed below.

## Download

Get `WiiU-Unity-Tools-<version>-win-x64.zip` from [Releases](../../releases), unzip it anywhere and run `WiiU-Unity-Tools.exe`.

## Quick start

1. Start the app. The first time, it asks for the Cafe SDK, CafeSDKDeluxe and the Wii U common key; all three can be set later.
2. Choose the Unity game's folder and open one of its Wii U builds.
3. Change what you need: [Build Settings](docs/build-settings.md), [Icon and boot files](docs/meta-files.md), [Wii U Manual](docs/manual.md).
4. [Make Image](docs/make-image.md), copy it to `sd:/install/` and install it with a title installer.

**Help** in the app's sidebar explains every page.

## Guides

| Guide | |
|---|---|
| [Unity for Wii U](docs/unity-for-wiiu.md) | Choosing a version, installing, performance, building and installing |
| [Getting started](docs/getting-started.md) | What the app needs, choosing a build, the pages, Settings |
| [Build Settings](docs/build-settings.md) | Title ID, names, region, save data, ratings, `cos.xml` |
| [Make Image](docs/make-image.md) | Download and update images, for devkits and retail consoles |
| [Icon, Boot Sound, Boot Logo, Boot Movie](docs/meta-files.md) | The files the Wii U Menu shows, and their limits |
| [Wii U Manual](docs/manual.md) | Normal and XHTML e-manuals |
| [Manual links](docs/MANUAL_LINKS.md) | What a link in a manual can open |
| [Profiling Tools](docs/profiling.md) | The Unity Profiler on a Wii U |
| [Logging](docs/logging.md) | The console's log over USB or the network |
| [Unity plugins](Unity/RPL/README.md) | The native plugins and how to build them |
| [Building from source](docs/building-from-source.md) | The app and the plugins |

## License

MIT, see [LICENSE](LICENSE).

- The button pictures in `App/Manual/Buttons` are from Kenney's [Input Prompts](https://kenney.nl/assets/input-prompts) (CC0).
- Retail packing follows [CafeSDKDeluxe](https://github.com/RetroAndDev/WiiUCafeSDKDeluxe) by Chloé (MIT licence, 2023) and runs its tools, which aren't included.
- Wii U and Nintendo are trademarks of Nintendo. This project isn't affiliated with or endorsed by Nintendo or Unity Technologies.

## AI

AI tools helped make this project: they wrote and checked code and documentation, and helped with the
research behind it.

- **[Claude Code](https://claude.com/claude-code)** by [Anthropic](https://www.anthropic.com/)
- **[Codex](https://openai.com/codex/)** by [OpenAI](https://openai.com/)
