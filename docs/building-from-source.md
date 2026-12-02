# Building from source

## The app

Requires the .NET 10 SDK.

```powershell
dotnet run --project .\App\WiiUUnityTools.csproj
```

To make a release (one self-contained exe, zipped with the README, the license and `docs`, in `release\`):

```powershell
.\release.ps1
```

The version is `<Version>` in `App\WiiUUnityTools.csproj`.

| Folder in `App` | Contents |
|---|---|
| (top) | `Program`, `MainForm` (the window and its sidebar) |
| `Pages` | One control per sidebar page |
| `Dialogs` | Start, setup, choosing a build, the key, manual music |
| `Controls` | Shared controls: sidebar buttons, waveform, picture canvas, field sheet |
| `Build` | Unity projects and builds: `app.xml`, `cos.xml`, `meta.xml`, title IDs, images, retail packing |
| `Formats` | Wii U files: BFLIM, SARC, boot sound, manual music (DSP-ADPCM), pictures, video |
| `Manual` | E-manuals: projects, editor, normal and XHTML builds, previews, demos, button pictures |
| `Profiling` | The Unity Profiler relay and recordings |
| `Logging` | Logs over USB (CAT-R) and TCP |
| `Common` | Settings, folders, theme, background jobs, ffmpeg, the browser, the web |

## The Unity plugins

The native plugins need the Cafe SDK and GHS MULTI. See [Unity/RPL/README.md](../Unity/RPL/README.md).
