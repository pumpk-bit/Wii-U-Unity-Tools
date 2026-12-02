#include <cafe/os.h>
#include <cafe/os/OSDynLoad.h>
#include <cafe/os/OSMemory.h>

/*
OverlayArenaPlugin: debug helpers. C# side: Assets/WiiU/Debug/OverlayArena.cs.
  OverlayArena_*  the overlay arena: 448 MB of extra memory at 0xA0000000, turned on by overlay_arena in cos.xml
                  (Assets/WiiU/Editor/WiiUOverlayArenaCosPatch.cs).
  Flight_*        flight-recorder rings in the arena (further down).
  Thread_*        thread core / priority pinning (at the end).

Plugin functions:

int OverlayArena_HasExports()                 ~ bit 0 = OSEnableOverlayArena, bit 1 = OSEnableOverlayArenaWithTimeout,
                                                bit 2 = OSIsEnabledOverlayArena were found in coreinit.
int OverlayArena_IsEnabled()                  ~ 1 if enabled, 0 if not, -1 if the OS doesn't export the function.
int OverlayArena_Enable(plain, addr, size, error)
                                              ~ returns 1 on success. plain = 0 uses the timeout version, which reports
                                                errors in *error. plain = 1 uses the plain call: it has no error code,
                                                waits for an overlay app to exit, and the OS can panic on a setup error.
u32 OverlayArena_NowMs()                      ~ OS time in milliseconds. It keeps counting while the title is in the background.
u32 OverlayArena_Fill(addr, bytes, seed)      ~ writes (word address ^ seed) to each word. Returns the time taken in microseconds.
u32 OverlayArena_Verify(addr, bytes, seed, wrong, zeros, firstAddr, firstValue)
                                              ~ checks the same pattern. Adds to *wrong and *zeros; the first wrong word is stored
                                                if *wrong was 0. Returns the time taken in microseconds.

The pattern depends on the address, so two addresses landing on the same memory are caught.
Fill and Verify log before each range, so the log shows which range was in use if one crashes.

The non-Dev functions aren't in the SDK headers. They're looked up at run time, so if the OS lacks one the title still
boots and the caller can report it (OverlayArena_HasExports). Their signatures come from the documented Dev versions.

The arena is a foreground resource: the SDK manual says the OS disables it on foreground release, so don't touch it
after HOME or a shutdown request until OverlayArena_IsEnabled says it's on again.
*/

extern "C" {

typedef BOOL (*IsEnabledFn)(void);
typedef void (*EnableFn)(BOOL allowAV, u32 *addr, u32 *size);
typedef BOOL (*EnableTimeoutFn)(BOOL allowAV, u32 timeout, u32 *error, u32 *addr, u32 *size);

static IsEnabledFn     s_isEnabled = 0;
static EnableFn        s_enable = 0;
static EnableTimeoutFn s_enableTimeout = 0;
static int             s_looked = 0;

static void *FindCoreinit(OSDynLoad_ModuleHandle module, const char *name)
{
    void *address = 0;
    int result = OSDynLoad_FindExport(module, 0, name, &address);
    OSReport("PLUGIN: OverlayArena export %s: result %d, address %p\n", name, result, address);
    return result == 0 ? address : 0;
}

static void LookUp()
{
    if (s_looked)
        return;
    s_looked = 1;

    OSDynLoad_ModuleHandle module;
    int result = OSDynLoad_Acquire("coreinit", &module);
    if (result != 0)
    {
        OSReport("PLUGIN: OverlayArena OSDynLoad_Acquire failed %d\n", result);
        return;
    }
    s_enable = (EnableFn)FindCoreinit(module, "OSEnableOverlayArena");
    s_enableTimeout = (EnableTimeoutFn)FindCoreinit(module, "OSEnableOverlayArenaWithTimeout");
    s_isEnabled = (IsEnabledFn)FindCoreinit(module, "OSIsEnabledOverlayArena");
    OSDynLoad_Release(module);
}

int rpl_entry(void * handle, int reason)
{
    OSReport("PLUGIN: OverlayArena. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

int OverlayArena_HasExports()
{
    LookUp();
    return (s_enable ? 1 : 0) | (s_enableTimeout ? 2 : 0) | (s_isEnabled ? 4 : 0);
}

int OverlayArena_IsEnabled()
{
    LookUp();
    return s_isEnabled ? (s_isEnabled() ? 1 : 0) : -1;
}

int OverlayArena_Enable(int plain, u32 *addr, u32 *size, u32 *error)
{
    LookUp();
    *addr = 0;
    *size = 0;
    *error = 0;

    if (plain)
    {
        if (!s_enable)
            return 0;
        OSReport("PLUGIN: OverlayArena calling OSEnableOverlayArena\n");
        s_enable(TRUE, addr, size);
        OSReport("PLUGIN: OverlayArena returned, addr %08x size %08x\n", *addr, *size);
        return *size != 0;
    }

    if (!s_enableTimeout)
        return 0;
    OSReport("PLUGIN: OverlayArena calling OSEnableOverlayArenaWithTimeout\n");
    BOOL ok = s_enableTimeout(TRUE, 5000, error, addr, size);
    OSReport("PLUGIN: OverlayArena returned %d, error %08x, addr %08x size %08x\n", ok, *error, *addr, *size);
    return ok ? 1 : 0;
}

u32 OverlayArena_NowMs()
{
    return (u32)OSTicksToMilliseconds(OSGetTime());
}

u32 OverlayArena_Fill(u32 addr, u32 bytes, u32 seed)
{
    OSReport("PLUGIN: OverlayArena fill %08x +%08x\n", addr, bytes);
    OSTime start = OSGetTime();
    volatile u32 *p = (volatile u32 *)addr;
    u32 words = bytes / 4;
    for (u32 i = 0; i < words; i++)
        p[i] = (addr + i * 4) ^ seed;
    return (u32)OSTicksToMicroseconds(OSGetTime() - start);
}

u32 OverlayArena_Verify(u32 addr, u32 bytes, u32 seed, u32 *wrong, u32 *zeros, u32 *firstAddr, u32 *firstValue)
{
    OSReport("PLUGIN: OverlayArena verify %08x +%08x\n", addr, bytes);
    OSTime start = OSGetTime();
    volatile u32 *p = (volatile u32 *)addr;
    u32 words = bytes / 4;
    u32 badCount = *wrong;
    u32 zeroCount = *zeros;
    for (u32 i = 0; i < words; i++)
    {
        u32 value = p[i];
        if (value != ((addr + i * 4) ^ seed))
        {
            if (badCount == 0)
            {
                *firstAddr = addr + i * 4;
                *firstValue = value;
            }
            badCount++;
            if (value == 0)
                zeroCount++;
        }
    }
    u32 micros = (u32)OSTicksToMicroseconds(OSGetTime() - start);
    *wrong = badCount;
    *zeros = zeroCount;
    return micros;
}

/*
Flight recorder: rings of frame records and log text in the arena.
The bookkeeping stays here, outside the arena. Every call checks that the arena is still on, because the OS disables it
on a foreground release (POWER, or HOME if it was allowed), and touching it then would crash.
Only the main thread writes; the save thread only reads, behind the counters.

int Flight_Begin(addr, frameBytes, recordBytes, logBytes)  ~ rings at addr. Returns the number of records that fit
                                                             (0 = sizes that can't work: nothing is written).
void Flight_End()                                          ~ no more writes or reads.
int Flight_Frame(head, headBytes, sections, sectionBytes)  ~ one record. Returns 0 if the arena went away, or the
                                                             record is bigger than recordBytes.
void Flight_Log(frame, time, type, text)                   ~ one log entry: frame, time, type, length, text padded to 4 bytes.
u32 Flight_FrameCount()                                    ~ records written since Flight_Begin (the ring keeps the last ones).
u32 Flight_LogBytes()                                      ~ log bytes written since Flight_Begin.
int Flight_ReadFrames(first, count, dest)                  ~ copies records first ... first + count - 1. 0 if the arena went
                                                             away, or the range wraps around the ring's end (read it in two).
int Flight_ReadLog(first, bytes, dest)                     ~ the same for log bytes.
*/

#define FLIGHT_MAX_LOG_TEXT 2048

static u8 *s_flightFrames = 0;
static u8 *s_flightLog = 0;
static u32 s_flightRecordBytes = 0;
static u32 s_flightFrameCapacity = 0;
static u32 s_flightLogCapacity = 0;
static volatile u32 s_flightFrameCount = 0;
static volatile u32 s_flightLogBytes = 0;
static volatile int s_flightActive = 0;

static int FlightOn()
{
    if (!s_flightActive)
        return 0;
    if (s_isEnabled && !s_isEnabled())
    {
        s_flightActive = 0;
        return 0;
    }
    return 1;
}

static void FlightCopy(u8 *dest, const u8 *src, u32 bytes)
{
    for (u32 i = 0; i < bytes; i++)
        dest[i] = src[i];
}

int Flight_Begin(u32 addr, u32 frameBytes, u32 recordBytes, u32 logBytes)
{
    LookUp();
    s_flightActive = 0;
    // The rings must not wrap past the end of the 32-bit address space.
    if (recordBytes == 0 || frameBytes < recordBytes || logBytes == 0 || addr == 0 ||
        frameBytes > 0xFFFFFFFFu - addr || logBytes > 0xFFFFFFFFu - addr - frameBytes)
    {
        OSReport("PLUGIN: Flight_Begin: bad sizes (frames %u, record %u, log %u)\n", frameBytes, recordBytes, logBytes);
        return 0;
    }
    s_flightFrames = (u8 *)addr;
    s_flightLog = (u8 *)addr + frameBytes;
    s_flightRecordBytes = recordBytes;
    s_flightFrameCapacity = frameBytes / recordBytes;
    s_flightLogCapacity = logBytes;
    s_flightFrameCount = 0;
    s_flightLogBytes = 0;
    s_flightActive = 1;
    return (int)s_flightFrameCapacity;
}

void Flight_End()
{
    s_flightActive = 0;
}

int Flight_Frame(const void *head, u32 headBytes, const void *sections, u32 sectionBytes)
{
    if (!FlightOn() || headBytes > s_flightRecordBytes || sectionBytes > s_flightRecordBytes - headBytes)
        return 0;
    if ((head == 0 && headBytes != 0) || (sections == 0 && sectionBytes != 0))
        return 0;
    u8 *slot = s_flightFrames + (s_flightFrameCount % s_flightFrameCapacity) * s_flightRecordBytes;
    FlightCopy(slot, (const u8 *)head, headBytes);
    FlightCopy(slot + headBytes, (const u8 *)sections, sectionBytes);
    s_flightFrameCount = s_flightFrameCount + 1;
    return 1;
}

static void FlightLogWrite(u32 *at, const void *data, u32 bytes)
{
    const u8 *src = (const u8 *)data;
    for (u32 i = 0; i < bytes; i++)
        s_flightLog[(*at + i) % s_flightLogCapacity] = src[i];
    *at += bytes;
}

void Flight_Log(int frame, float time, int type, const char *text)
{
    if (!FlightOn() || text == 0)
        return;
    u32 length = 0;
    while (length < FLIGHT_MAX_LOG_TEXT && text[length] != 0)
        length++;

    u32 at = s_flightLogBytes;
    u32 lengthWord = length;
    FlightLogWrite(&at, &frame, 4);
    FlightLogWrite(&at, &time, 4);
    FlightLogWrite(&at, &type, 4);
    FlightLogWrite(&at, &lengthWord, 4);
    FlightLogWrite(&at, text, length);
    u32 zero = 0;
    FlightLogWrite(&at, &zero, (4 - (length & 3)) & 3);
    s_flightLogBytes = at;
}

u32 Flight_FrameCount()
{
    return s_flightFrameCount;
}

u32 Flight_LogBytes()
{
    return s_flightLogBytes;
}

int Flight_ReadFrames(u32 first, u32 count, void *dest)
{
    if (!FlightOn() || dest == 0 || count > s_flightFrameCapacity ||
        (first % s_flightFrameCapacity) + count > s_flightFrameCapacity)
        return 0;
    FlightCopy((u8 *)dest, s_flightFrames + (first % s_flightFrameCapacity) * s_flightRecordBytes, count * s_flightRecordBytes);
    return 1;
}

int Flight_ReadLog(u32 first, u32 bytes, void *dest)
{
    if (!FlightOn() || dest == 0)
        return 0;
    u8 *out = (u8 *)dest;
    for (u32 i = 0; i < bytes; i++)
        out[i] = s_flightLog[(first + i) % s_flightLogCapacity];
    return 1;
}

/* ---------------------------------------------------------------- threads (not arena related; this is the debug plugin)

A Cafe thread runs on the core that created it and is never moved (SDK: Tips > Multicore Processing), so a Mono worker
thread started from Unity's main thread shares the main core. OSSetThreadAffinity only works on a thread that is
asleep or not running (SDK man page), so a thread can't move itself. The worker publishes its
handle with Thread_Self, and another thread pins it with Thread_PinThread while the worker sleeps.

int Thread_Info()                      ~ the calling thread: (core << 8) | priority. Priority 0 is highest, 31 lowest.
u32 Thread_Self()                      ~ the calling thread's OSThread pointer, for Thread_PinThread.
int Thread_PinThread(thread, core, priority)
                                       ~ sets that thread's affinity to core 0..2 and its priority (-1 keeps either).
                                         Returns (affinity ok << 16) | (priority ok << 17) | (affinity mask << 8) | priority.
int Thread_Pin(core, priority)         ~ the same on the calling thread. The affinity part is refused while running.
*/

// Affinity to core 0..2 and priority 0..31 (anything else: unchanged). Reports whether the OS accepted each.
static void SetThread(OSThread *t, int core, int priority, BOOL *affinityOk, BOOL *priorityOk)
{
    *affinityOk = TRUE;
    *priorityOk = TRUE;
    if (core >= 0 && core <= 2)
        *affinityOk = OSSetThreadAffinity(t, (u16)(1u << core));
    if (priority >= 0 && priority <= 31)
        *priorityOk = OSSetThreadPriority(t, priority);
}

u32 Thread_Self()
{
    return (u32)OSGetCurrentThread();
}

int Thread_PinThread(u32 thread, int core, int priority)
{
    OSThread *t = (OSThread *)thread;
    if (!t)
        return 0;
    BOOL affinityOk, priorityOk;
    SetThread(t, core, priority, &affinityOk, &priorityOk);
    u16 mask = OSGetThreadAffinity(t);
    int prio = OSGetThreadPriority(t);
    OSReport("PLUGIN: Thread_PinThread %p: core %d %s, prio %d %s -> affinity mask %x, prio %d\n", t, core,
             affinityOk ? "ok" : "refused", priority, priorityOk ? "ok" : "refused", mask, prio);
    return (affinityOk ? 1 << 16 : 0) | (priorityOk ? 1 << 17 : 0) | ((mask & 0xFF) << 8) | (prio & 0xFF);
}

int Thread_Info()
{
    OSThread *self = OSGetCurrentThread();
    return (int)(OSGetCoreId() << 8) | (OSGetThreadPriority(self) & 0xFF);
}

int Thread_Pin(int core, int priority)
{
    OSThread *self = OSGetCurrentThread();
    int before = Thread_Info();
    BOOL affinityOk, priorityOk;
    SetThread(self, core, priority, &affinityOk, &priorityOk);
    OSYieldThread();
    int after = Thread_Info();
    OSReport("PLUGIN: Thread_Pin %p: core %d prio %d -> core %d (%s) prio %d (%s)\n", self, before >> 8, before & 0xFF,
             after >> 8, affinityOk ? "ok" : "refused", after & 0xFF, priorityOk ? "ok" : "refused");
    return after;
}

}
