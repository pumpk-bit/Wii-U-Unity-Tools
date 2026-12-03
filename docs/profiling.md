# Profiling Tools

Connects the Unity Profiler to a Wii U. The Wii U and the Editor write message IDs in different byte orders, so they can't talk directly. The app sits between them, swaps the IDs and passes everything else through. It leaves out the occasional damaged frame from the Wii U, which would crash the Editor.

It works on a retail Wii U (with Aroma) as well as a development one. Only Unity 2017.1.3p3 (Unity for Wii U 4.0.2) works. 2017.1.2p3's player sends no frames. The page reads the version from the build and warns on **Start** if it's another one.

## Connecting

1. Build the title as a **Development Build**, without **Autoconnect Profiler**.
2. Press **Start**, then start the title. The app finds the Wii U by the announcement it broadcasts, which the Windows firewall must let through.
3. In the Editor's Profiler, choose **Active Player > Enter IP** and enter `127.0.0.1` (this app; the Wii U's own address doesn't work). The Editor may also list it by itself as "WiiUPlayer via relay".

**Live** shows frame times, memory, SetPass calls and how much data arrives; the log also shows the title's own log lines. Profiling keeps running while other pages are shown and stops when the window closes. Run only one at a time.

The app listens for the Editor on port 55000, or the next free port up to 55511 if Windows reserves 55000 (Hyper-V, WSL and Docker reserve ranges: `netsh interface ipv4 show excludedportrange protocol=tcp`). The Editor finds it either way.

## Recordings

**Save the files** (on or off at any time) records each session in a folder named by date, in `%APPDATA%\WiiU-Unity-Tools\Profiles` or a folder of your choice:

| File | Contents |
|---|---|
| `w2p_in.bin` | every message from the Wii U |
| `e2p_in.bin` | every message from the Editor |
| `messages.txt` | one line per message: time, direction, ID, size, send time |

Saving stops when less than 1 GB of disk space is free.

**Report** reads a recording and writes `report.txt` next to it: frame times, the longest frames, the biggest parts of each thread, memory, rendering, audio and log lines, with the same figures as the Unity Editor.

The Unity Editor can't open these recordings. To look at a session in the Editor later, save it from the Editor's Profiler window instead.

## On the console itself

For numbers without the Editor, the [Unity plugins](../Unity/RPL/README.md) include `CpuStats` (CPU time per core and thread) and `GpuTimer` (GPU time per pass).
