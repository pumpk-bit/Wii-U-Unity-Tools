# CpuStatsPlugin

CPU time per thread on the Wii U, to see which of the title's threads use each core. The C# side is `Assets/WiiU/Debug/CpuStats.cs`, and `Assets/WiiU/Examples/CpuStatsExample.cs` shows it on screen.

`OSGetThreadCoreTime` is in the SDK headers and libraries but not in the SDK's HTML docs. If it reads 0 on a console's OS, `CpuStats.Status` says so and the numbers stay 0.

## Build

```powershell
.\build.ps1   # builds build\CpuStatsPlugin.rpl and copies it to Assets\Plugins\WiiU
```

## How it works

Call `CpuStats_Sample()` once per frame, always from the same thread. It walks the title's thread list with `OSGetActiveThreadLink`, starting from the current thread. For each thread it reads `OSGetThreadCoreTime(thread, 1 << core)` for cores 0 to 2 and keeps the difference since the previous sample. It also reads the thread's own `wakeCount` and `sumWakeDelta`, the time from being woken to running.

**Limits:**
- Only this title's threads are in the list. The core totals are the time the title's threads used; time the system spends on a core doesn't show.
- The thread list isn't locked: the SDK has no lock for it. A thread that ends on another core while being read could give bad numbers, or very rarely crash. Unity's threads live as long as the title, so this is a small risk.
- A thread's first sample reads 0, because there's nothing to compare with yet.
- At most 48 threads. Any beyond that are counted in `overflow`.

## Functions

| Function | |
|---|---|
| `int CpuStats_Sample()` | Takes a sample. Returns the thread count, or -1 if called from a different thread than the first call. |
| `int CpuStats_Threads(CpuStatsThread *out, int max)` | Copies the last sample's threads. Returns the count, or -1 if a sample was being written the whole time (try again). Safe from any thread. |
| `int CpuStats_Latest(u32 out[6])` | Totals: `[0]` sample interval in µs, `[1..3]` µs the title's threads ran on core 0, 1, 2, `[4]` thread count, `[5]` sequence number. Returns the sequence number (0 = none yet), or -1 as above. |
| `void CpuStats_SetQuiet(int)` | 1 turns off the serial report. By default it prints one every 5 s. |

`CpuStatsThread` is 76 bytes, big-endian on the console. All fields are 32-bit, then the name:

| Offset | Field | |
|---|---|---|
| 0 | `thread` | OSThread address, used as an id |
| 4 | `id` | OSThread `threadId` (0x8000 = not numbered) |
| 8 | `priority` | |
| 12 | `affinity` | `OS_THREAD_ATTR_AFFINITY_*` bits: 1, 2, 4 = core 0, 1, 2 |
| 16 | `state` | 1 ready, 2 running, 4 waiting |
| 20 | `us[3]` | µs it ran on each core in this interval |
| 32 | `wakes` | times woken in this interval |
| 36 | `waitAvgUs` | average wait from woken to running, this interval |
| 40 | `waitMaxUs` | the OS's maximum wait since the thread started |
| 44 | `name[32]` | `OSGetThreadName`, null-terminated |

The C# version (as in `CpuStats.cs`):

```csharp
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
struct CpuStatsThread
{
    public uint Thread; public int Id; public int Priority; public uint Affinity; public uint State;
    public uint Us0, Us1, Us2;
    public uint Wakes, WaitAvgUs, WaitMaxUs;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
}
[DllImport("CpuStatsPlugin")] static extern int CpuStats_Sample();
[DllImport("CpuStatsPlugin")] static extern int CpuStats_Latest(uint[] words);
```

For per-frame recording without allocating, use `CpuStats_Latest` with a reused `uint[6]`. `CpuStats_Threads` with a struct array marshals strings, so call it now and then, not every frame.

## Serial report

Every 5 s unless quiet:

```
PLUGIN: CpuStats 5000 ms | our threads: core0 12.3% core1 71.0% core2 40.2% | overflow 0, wrong thread 0
PLUGIN: CpuStats   <thread name>           id     1 | c0   0.0 c1  70.1 c2   0.0 % | 300 wakes, wait avg 15 us
```

Threads under 0.1% that never woke are left out.
