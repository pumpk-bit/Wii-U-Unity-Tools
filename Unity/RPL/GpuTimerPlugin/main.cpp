#include <cafe/os.h>
#include <cafe/gx2.h>

/*
GpuTimerPlugin: GPU pass timer. C# side: Assets/WiiU/Debug/GpuTimer.cs.

At each marker the render thread asks the GPU to write its 27 MHz counter once all earlier work has
finished (GX2SampleBottomGPUCycle). Results are read back a few frames later and never waited for, so this doesn't stall
the GPU. Results go to the serial log, every 5 seconds and whenever the label changes.

Plugin functions:

void *GpuTimer_GetEvent()      ~ the function for GL.IssuePluginEvent and CommandBuffer.IssuePluginEvent. Its argument is a marker id.
void GpuTimer_SetLabel(label)  ~ a number printed with the results. Changing it starts a new set of results.
void GpuTimer_SetQuiet(quiet)  ~ 1: no serial reports (a caller reads GpuTimer_Latest instead). The totals still reset every 5 s.
int GpuTimer_Latest(out)       ~ the last finished frame, for C# (GpuTimer.Latest): copies LATEST_WORDS words to out and returns its
                                 sequence number (0 = none yet). out[0] tag, [1] GPU frame us, [2] pacing us, [3] end lag us,
                                 [4 ...] per marker id: us since the marker before it, summed if it fired more than once.

FrameStart can carry a tag: marker id MARKER_TAGGED + n is FrameStart with tag n (GpuTimer.IssueFrameStart, e.g. Time.frameCount),
so a caller can match a GPU frame to the CPU frame that issued it.

A frame's markers run from MARKER_FRAME_START to MARKER_FRAME_END. A marker's time is measured from the previous marker
that fired, so "AfterShadowMap" is the shadow map pass as long as BeforeShadowMap fired right before it.

Reading the results:
    pacing     ~ GPU time from one frame's start to the next.
    GPU frame  ~ first marker to last marker. It counts time the GPU spends idle between passes too, so it's an upper limit.
    lag        ~ how long after the CPU issued a marker the GPU reached it. A large lag means the GPU was behind the CPU.
                 Near zero means the GPU was keeping up, and the time may be the CPU feeding it, not the GPU working.
    backward   ~ markers that went back in time. Anything but 0 means the results can't be trusted.
    wrong thread ~ calls not on the thread that made the first call. They're skipped, because GX2 isn't thread safe.
*/

extern "C" {

#define MARKER_FRAME_START 0
#define MARKER_FRAME_END   16
#define MARKER_COUNT       17
#define RING_FRAMES        8
#define FRAME_SAMPLES      32
#define COUNTER_PER_US     27
#define REPORT_US          5000000
#define MARKER_TAGGED      0x100
#define LATEST_WORDS       (4 + MARKER_COUNT)

static const char *const s_names[MARKER_COUNT] =
{
    "FrameStart",
    "BeforeDepth", "AfterDepth",
    "BeforeShadowMap", "AfterShadowMap",
    "BeforeMask", "AfterMask",
    "BeforeOpaque", "AfterOpaque",
    "BeforeSkybox", "AfterSkybox",
    "BeforeAlpha", "AfterAlpha",
    "BeforeImageFx", "AfterImageFx",
    "AfterEverything",
    "FrameEnd",
};

struct Frame
{
    u32 count;
    u32 tag;
    u8 ids[FRAME_SAMPLES];
    u64 cpu[FRAME_SAMPLES];
};

struct MarkerStats
{
    u64 sum, max, lagSum;
    u32 fires;
};

// Written by the GPU. Rows fill whole cache lines, so invalidating one can't lose other data.
static u64 s_gpu[RING_FRAMES][FRAME_SAMPLES] __attribute__((aligned(64)));
static Frame s_frames[RING_FRAMES];
static MarkerStats s_stats[MARKER_COUNT];

static OSThread *s_thread = 0;
static u32 s_write = 0, s_read = 0;
static volatile int s_label = 0;
static int s_reportLabel = 0;
static int s_printOrder = 1;

static u64 s_lastStart = 0, s_reportStart = 0;
static u64 s_frameSum = 0, s_frameMax = 0, s_paceSum = 0, s_lagSum = 0, s_lagMax = 0;
static u32 s_frameCount = 0, s_paceCount = 0, s_dropped = 0, s_backward = 0, s_wrongThread = 0, s_overflow = 0;
static volatile int s_quiet = 0;

// The last finished frame, written by the render thread. s_latestSeq is odd while it is being written.
static volatile u32 s_latest[LATEST_WORDS];
static volatile u32 s_latestSeq = 0;

static u32 ToUs(u64 counter)
{
    return (u32)(counter / COUNTER_PER_US);
}

static u32 Average(u64 sum, u32 count)
{
    return count != 0 ? ToUs(sum / count) : 0;
}

static void Report()
{
    if (s_frameCount != 0 && !s_quiet)
    {
        OSReport("PLUGIN: GpuTimer label %d | %u frames, %u dropped | pacing avg %u us | GPU frame avg %u max %u us | end lag avg %u max %u us | backward %u, wrong thread %u, overflow %u\n",
                 s_reportLabel, s_frameCount, s_dropped, Average(s_paceSum, s_paceCount), Average(s_frameSum, s_frameCount), ToUs(s_frameMax),
                 Average(s_lagSum, s_frameCount), ToUs(s_lagMax), s_backward, s_wrongThread, s_overflow);

        for (int id = 0; id < MARKER_COUNT; id++)
        {
            MarkerStats *m = &s_stats[id];
            if (m->fires != 0)
                OSReport("PLUGIN: GpuTimer   %-16s avg %6u max %6u us | %u fires | lag avg %u us\n",
                         s_names[id], Average(m->sum, m->fires), ToUs(m->max), m->fires, Average(m->lagSum, m->fires));
        }
    }

    for (int id = 0; id < MARKER_COUNT; id++)
    {
        s_stats[id].sum = s_stats[id].max = s_stats[id].lagSum = 0;
        s_stats[id].fires = 0;
    }
    s_frameSum = s_frameMax = s_paceSum = s_lagSum = s_lagMax = 0;
    s_frameCount = s_paceCount = s_dropped = s_backward = s_wrongThread = s_overflow = 0;
    s_reportStart = 0;
}

static u64 Lag(u64 gpu, u64 cpu)
{
    u64 cpuAsGpu = GX2CPUTimeToGPUTime(cpu);
    return gpu > cpuAsGpu ? gpu - cpuAsGpu : 0;
}

static void AddFrame(const Frame *frame, const u64 *gpu)
{
    u32 count = frame->count;

    if (s_printOrder)
    {
        s_printOrder = 0;
        OSReport("PLUGIN: GpuTimer marker order:");
        for (u32 i = 0; i < count; i++)
            OSReport(" %s", s_names[frame->ids[i]]);
        OSReport("\n");
    }

    for (u32 i = 1; i < count; i++)
    {
        if (gpu[i] < gpu[i - 1])
        {
            s_backward++;
            return;
        }
    }

    for (u32 i = 1; i < count; i++)
    {
        MarkerStats *m = &s_stats[frame->ids[i]];
        u64 delta = gpu[i] - gpu[i - 1];
        m->sum += delta;
        if (delta > m->max)
            m->max = delta;
        m->lagSum += Lag(gpu[i], frame->cpu[i]);
        m->fires++;
    }

    u64 total = gpu[count - 1] - gpu[0];
    u64 lag = Lag(gpu[count - 1], frame->cpu[count - 1]);

    s_latestSeq = s_latestSeq + 1;
    OSMemoryBarrier();
    s_latest[0] = frame->tag;
    s_latest[1] = ToUs(total);
    s_latest[2] = s_lastStart != 0 && gpu[0] > s_lastStart ? ToUs(gpu[0] - s_lastStart) : 0;
    s_latest[3] = ToUs(lag);
    for (int id = 0; id < MARKER_COUNT; id++)
        s_latest[4 + id] = 0;
    for (u32 i = 1; i < count; i++)
        s_latest[4 + frame->ids[i]] += ToUs(gpu[i] - gpu[i - 1]);
    OSMemoryBarrier();
    s_latestSeq = s_latestSeq + 1;
    s_frameSum += total;
    if (total > s_frameMax)
        s_frameMax = total;
    s_lagSum += lag;
    if (lag > s_lagMax)
        s_lagMax = lag;
    s_frameCount++;

    if (s_lastStart != 0 && gpu[0] > s_lastStart)
    {
        s_paceSum += gpu[0] - s_lastStart;
        s_paceCount++;
    }
    s_lastStart = gpu[0];

    if (s_reportStart == 0)
        s_reportStart = gpu[0];
}

// Takes every finished frame without waiting. A frame the GPU hasn't reached stays for the next call.
static void Drain()
{
    while (s_read != s_write)
    {
        u32 slot = s_read % RING_FRAMES;
        const Frame *frame = &s_frames[slot];

        if (frame->count >= 2)
        {
            if (!GX2GetGPUCycleReady(&s_gpu[slot][frame->count - 1]))
                break;
            DCInvalidateRange(s_gpu[slot], sizeof(s_gpu[slot]));

            if (s_label != s_reportLabel)
            {
                Report();
                s_reportLabel = s_label;
                s_lastStart = 0;
                s_printOrder = 1;
            }
            AddFrame(frame, s_gpu[slot]);
            if (s_reportStart != 0 && s_lastStart > s_reportStart && ToUs(s_lastStart - s_reportStart) >= REPORT_US)
                Report();
        }
        s_read++;
    }

    // The ring is full and the oldest frame never finished. Give up on it rather than stop for good.
    if (s_write - s_read >= RING_FRAMES - 1)
    {
        s_read++;
        s_dropped++;
    }
}

static void OnMarker(int id)
{
    u32 tag = 0;
    if (id >= MARKER_TAGGED)
    {
        tag = (u32)(id - MARKER_TAGGED);
        id = MARKER_FRAME_START;
    }
    if (id < 0 || id >= MARKER_COUNT)
        return;

    OSThread *thread = OSGetCurrentThread();
    if (s_thread == 0)
    {
        s_thread = thread;
        OSReport("PLUGIN: GpuTimer first marker %s on thread %p, core %d\n", s_names[id], thread, OSGetCoreId());
    }
    else if (thread != s_thread)
    {
        s_wrongThread++;
        return;
    }

    u32 slot = s_write % RING_FRAMES;
    Frame *frame = &s_frames[slot];
    if (id == MARKER_FRAME_START)
    {
        frame->count = 0;
        frame->tag = tag;
    }

    if (frame->count < FRAME_SAMPLES)
    {
        u32 index = frame->count;
        frame->ids[index] = (u8)id;
        frame->cpu[index] = (u64)OSGetTime();
        GX2SampleBottomGPUCycle(&s_gpu[slot][index]);
        frame->count = index + 1;
    }
    else
    {
        s_overflow++;
    }

    if (id == MARKER_FRAME_END)
    {
        s_write++;
        s_frames[s_write % RING_FRAMES].count = 0;
        Drain();
    }
}

int rpl_entry(void *handle, int reason)
{
    OSReport("PLUGIN: GpuTimer. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

void *GpuTimer_GetEvent()
{
    return (void *)OnMarker;
}

void GpuTimer_SetLabel(int label)
{
    s_label = label;
}

void GpuTimer_SetQuiet(int quiet)
{
    s_quiet = quiet;
}

int GpuTimer_Latest(u32 *out)
{
    if (out == 0)
        return -1;
    for (int attempt = 0; attempt < 8; attempt++)
    {
        u32 before = s_latestSeq;
        if (before & 1)
            continue;
        OSMemoryBarrier();
        for (int i = 0; i < LATEST_WORDS; i++)
            out[i] = s_latest[i];
        OSMemoryBarrier();
        if (s_latestSeq == before)
            return (int)(before >> 1);
    }
    return -1;   // being written all the time: try next frame
}

}
