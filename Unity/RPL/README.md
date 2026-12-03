# Wii U native plugins (.rpl)

The C++ source of the Wii U plugins in `../Assets/Plugins/WiiU`, one folder each. Unity 2017.1.3p3 (Unity for Wii U 4.0.2).

| Plugin | Does | C# binding | Example |
|---|---|---|---|
| SdCardPlugin | SD card mount, pull-safe file reads, AAC/H.264 decode | `Runtime/SdCard`, `SdFileStream`, `SdWatch`, `SdVideoPlayer`, `M4aLoader` | `SdCardExample` |
| CafeAudioPlugin | Music through AX, so it reaches the GamePad too | `Runtime/CafeAudio` (`CafePlayer`, `CafeSongSync`) | `CafeAudioExample` |
| PadPlugin | Pro Controller / Classic Controller buttons and sticks (WPAD) | `Runtime/WiiPad` | `WiiPadExample` |
| CpuStatsPlugin | CPU time per thread and core for this title | `Debug/CpuStats` | `CpuStatsExample` |
| GpuTimerPlugin | GPU pass timer (GX2 cycle markers, read back without stalling) | `Debug/GpuTimer` | `GpuTimerExample` |
| OverlayArenaPlugin | 448 MB overlay arena, flight-recorder rings, thread pinning (see `OVERLAY_ARENA.md`) | `Debug/OverlayArena` | `OverlayArenaExample` |
| SparkCapturePlugin | SPARK frame capture on a devkit (Development builds only) | `Debug/SparkCapture` | `SparkCaptureExample` |

The bindings are in `../Assets/WiiU/` and the examples in `../Assets/WiiU/Examples/`. `SdVideoPlayer` also needs the shader in `../Assets/WiiU/Resources/`. `../Assets/WiiU/Editor/` has the build-time `cos.xml` patches: `WiiUSdCardCosPatch` (SD card access) and `WiiUOverlayArenaCosPatch` (overlay arena). Unity packs the WUMAD and install image before these run, so `WiiUOverlayArenaCosPatch` packs them again afterwards with `createMaster.cmd`; that needs `CAFE_ROOT` set for the Editor.

The SD card decoders (`SdVideoPlayer`, `M4aLoader`) share one AAC decoder: load an `.m4a` only while no video with sound is open.

## Building

You need the Cafe SDK and the GHS MULTI compiler. Set two environment variables, then run the plugin's `build.ps1`:

```powershell
$env:CAFE_ROOT = '<the Cafe SDK folder>'
$env:GHS_ROOT = '<the GHS MULTI install with cxppc.exe>'
.\build.ps1
```

The build goes to the plugin's `build` folder and the `.rpl` is copied to `../Assets/Plugins/WiiU`. SparkCapturePlugin is the exception: it copies only with `-InstallTo <Unity project>`.
