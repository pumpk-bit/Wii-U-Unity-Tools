#include <cafe/os.h>
#include <string.h>

/*
CpuStatsPlugin: CPU time per thread. C# side: Assets/WiiU/Debug/CpuStats.cs.

Each call to CpuStats_Sample walks the title's thread list and measures how long each thread ran on
each core since the previous call, with OSGetThreadCoreTime. Only this title's threads are in the list, so "core busy"
means "busy with our threads": time the system itself spends on a core doesn't show.

Plugin functions:

int CpuStats_Sample()                 ~ call once per frame (or less often), always from the same thread. Returns the
                                        number of threads found, or -1 if called from another thread (skipped).
int CpuStats_Threads(out, max)        ~ copies the last sample's threads (CpuStatsThread, below) to out, at most max.
                                        Returns how many, or -1 if a sample was being written all the time (try again).
                                        Safe from any thread.
int CpuStats_Latest(out)              ~ the last sample's totals, LATEST_WORDS words: [0] sample interval us,
                                        [1] [2] [3] us our threads ran on core 0, 1, 2, [4] thread count, [5] sample
                                        sequence number. Returns the sequence number (0 = none yet), -1 as above.
void CpuStats_SetQuiet(quiet)         ~ 1: no serial reports. 0 (default): a report every 5 s.

A thread's time in the first sample it appears in is 0, since there is nothing to compare with yet.

Wake numbers come from the OSThread itself: wakeCount, and sumWakeDelta = time from being woken to running. A high
average wait means the thread was ready but couldn't get a core. The maximum is the OS's own, since the thread started.

Walking the thread list is not locked against threads ending on other cores at the same moment (the SDK has no lock for
it). Unity's threads live as long as the title, so this is a small risk, but a thread that ends while being read could
give bad numbers or, very rarely, a crash. Threads with a bad tag or state NONE / MORIBUND are skipped.
*/

extern "C" {

#define MAX_THREADS    48
#define CORES          3
#define NAME_BYTES     32
#define REPORT_US      5000000
#define LATEST_WORDS   6

struct CpuStatsThread
{
    u32 thread;          // OSThread address, as an id
    s32 id;              // OSThread threadId (0x8000 = not numbered)
    s32 priority;
    u32 affinity;        // OS_THREAD_ATTR_AFFINITY_* bits
    u32 state;           // OS_THREAD_STATE_*
    u32 us[CORES];       // us it ran on each core this interval
    u32 wakes;           // times woken this interval
    u32 waitAvgUs;       // average wait from woken to running, this interval
    u32 waitMaxUs;       // the OS's maximum wait, since the thread started
    char name[NAME_BYTES];
};

struct Slot
{
    OSThread *thread;
    s16 id;
    int seen;
    u64 core[CORES];
    u64 wakes;
    u64 wakeSum;
    // totals since the last report
    u64 reportCore[CORES];
    u64 reportWakes;
    u64 reportWakeSum;
};

static Slot s_slots[MAX_THREADS];
static OSThread *s_walk[MAX_THREADS];

static OSThread *s_owner = 0;
static OSTime s_lastTime = 0, s_reportStart = 0;
static u32 s_wrongThread = 0, s_overflow = 0;
static volatile int s_quiet = 0;

// The last sample. s_seq is odd while it is being written.
static CpuStatsThread s_out[MAX_THREADS];
static volatile u32 s_outCount = 0;
static volatile u32 s_latest[LATEST_WORDS];
static volatile u32 s_seq = 0;

static u32 ToUs(u64 ticks)
{
    return (u32)OSTicksToMicroseconds(ticks);
}

static int Usable(OSThread *t)
{
    return t != 0 && t->txtTag == OSTHREAD_TXT_TAG && t->state != OS_THREAD_STATE_NONE && t->state != OS_THREAD_STATE_MORIBUND;
}

// Every thread in the active list: back from the current thread to the first, then forward to the last.
static int Walk()
{
    OSThreadLink link;
    OSThread *first = OSGetCurrentThread();
    for (int i = 0; i < 4 * MAX_THREADS; i++)
    {
        if (!OSGetActiveThreadLink(first, &link) || link.prev == 0 || link.prev == first)
            break;
        first = link.prev;
    }

    int count = 0;
    OSThread *t = first;
    for (int i = 0; t != 0 && i < 4 * MAX_THREADS; i++)
    {
        int repeat = 0;
        for (int j = 0; j < count; j++)
            repeat |= s_walk[j] == t;
        if (repeat)
            break;
        if (count == MAX_THREADS)
        {
            s_overflow++;
            break;
        }
        s_walk[count++] = t;
        if (!OSGetActiveThreadLink(t, &link))
            break;
        t = link.next;
    }
    return count;
}

static Slot *Find(OSThread *t, int *isNew)
{
    Slot *free = 0;
    for (int i = 0; i < MAX_THREADS; i++)
    {
        Slot *s = &s_slots[i];
        if (s->thread == t && s->id == t->threadId)
        {
            *isNew = 0;
            return s;
        }
        if (s->thread == 0 && free == 0)
            free = s;
    }
    if (free != 0)
    {
        memset(free, 0, sizeof(*free));
        free->thread = t;
        free->id = t->threadId;
        *isNew = 1;
    }
    return free;
}

static u64 Delta(u64 now, u64 *last)
{
    u64 d = now >= *last ? now - *last : 0;
    *last = now;
    return d;
}

// Starts a new report period: clears the per-thread totals.
static void ResetReport(OSTime now)
{
    for (int i = 0; i < MAX_THREADS; i++)
    {
        for (int c = 0; c < CORES; c++)
            s_slots[i].reportCore[c] = 0;
        s_slots[i].reportWakes = 0;
        s_slots[i].reportWakeSum = 0;
    }
    s_overflow = s_wrongThread = 0;
    s_reportStart = now;
}

static void Report(OSTime now)
{
    u64 span = (u64)(now - s_reportStart);
    if (span == 0)
        return;
    u64 coreSum[CORES] = { 0, 0, 0 };
    for (int i = 0; i < MAX_THREADS; i++)
        for (int c = 0; c < CORES; c++)
            coreSum[c] += s_slots[i].reportCore[c];

    OSReport("PLUGIN: CpuStats %u ms | our threads: core0 %u.%u%% core1 %u.%u%% core2 %u.%u%% | overflow %u, wrong thread %u\n",
             ToUs(span) / 1000,
             (u32)(coreSum[0] * 1000 / span) / 10, (u32)(coreSum[0] * 1000 / span) % 10,
             (u32)(coreSum[1] * 1000 / span) / 10, (u32)(coreSum[1] * 1000 / span) % 10,
             (u32)(coreSum[2] * 1000 / span) / 10, (u32)(coreSum[2] * 1000 / span) % 10,
             s_overflow, s_wrongThread);

    for (int i = 0; i < MAX_THREADS; i++)
    {
        Slot *s = &s_slots[i];
        if (s->thread == 0)
            continue;
        u64 total = s->reportCore[0] + s->reportCore[1] + s->reportCore[2];
        if (total * 1000 / span >= 1 || s->reportWakes != 0)   // skip threads under 0.1% that never woke
        {
            const char *name = Usable(s->thread) ? OSGetThreadName(s->thread) : 0;
            u32 p[CORES];
            for (int c = 0; c < CORES; c++)
                p[c] = (u32)(s->reportCore[c] * 1000 / span);
            OSReport("PLUGIN: CpuStats   %-24s id %5d | c0 %3u.%u c1 %3u.%u c2 %3u.%u %% | %u wakes, wait avg %u us\n",
                     name != 0 ? name : "(no name)", (int)s->id, p[0] / 10, p[0] % 10, p[1] / 10, p[1] % 10, p[2] / 10, p[2] % 10,
                     (u32)s->reportWakes, s->reportWakes != 0 ? ToUs(s->reportWakeSum / s->reportWakes) : 0);
        }
    }
    ResetReport(now);
}

int CpuStats_Sample()
{
    OSThread *self = OSGetCurrentThread();
    if (s_owner == 0)
    {
        s_owner = self;
        OSReport("PLUGIN: CpuStats first sample on thread %p, core %d\n", self, OSGetCoreId());
    }
    else if (self != s_owner)
    {
        s_wrongThread++;
        return -1;
    }

    OSTime now = OSGetTime();
    u64 interval = s_lastTime != 0 && now > s_lastTime ? (u64)(now - s_lastTime) : 0;
    s_lastTime = now;
    if (s_reportStart == 0)
        s_reportStart = now;

    for (int i = 0; i < MAX_THREADS; i++)
        s_slots[i].seen = 0;

    int count = Walk();
    u64 coreSum[CORES] = { 0, 0, 0 };
    u32 outCount = 0;

    s_seq = s_seq + 1;
    OSMemoryBarrier();

    for (int i = 0; i < count; i++)
    {
        OSThread *t = s_walk[i];
        if (!Usable(t))
            continue;
        int isNew;
        Slot *s = Find(t, &isNew);
        if (s == 0)
        {
            s_overflow++;
            continue;
        }
        s->seen = 1;

        CpuStatsThread *o = &s_out[outCount++];
        memset(o, 0, sizeof(*o));
        o->thread = (u32)t;
        o->id = t->threadId;
        o->priority = OSGetThreadPriority(t);
        o->affinity = OSGetThreadAffinity(t);
        o->state = t->state;
        o->waitMaxUs = ToUs((u64)t->maxWakeDelta);
        const char *name = OSGetThreadName(t);
        if (name != 0)
            strncpy(o->name, name, NAME_BYTES - 1);

        for (int c = 0; c < CORES; c++)
        {
            u64 d = Delta((u64)OSGetThreadCoreTime(t, (u16)(1u << c)), &s->core[c]);
            if (!isNew)
            {
                o->us[c] = ToUs(d);
                coreSum[c] += d;
                s->reportCore[c] += d;
            }
        }
        u64 wakes = Delta(t->wakeCount, &s->wakes);
        u64 wakeSum = Delta((u64)t->sumWakeDelta, &s->wakeSum);
        if (!isNew)
        {
            o->wakes = (u32)wakes;
            o->waitAvgUs = wakes != 0 ? ToUs(wakeSum / wakes) : 0;
            s->reportWakes += wakes;
            s->reportWakeSum += wakeSum;
        }
    }

    for (int i = 0; i < MAX_THREADS; i++)
        if (!s_slots[i].seen)
            s_slots[i].thread = 0;

    s_outCount = outCount;
    s_latest[0] = ToUs(interval);
    for (int c = 0; c < CORES; c++)
        s_latest[1 + c] = ToUs(coreSum[c]);
    s_latest[4] = outCount;
    s_latest[5] = (s_seq + 1) >> 1;
    OSMemoryBarrier();
    s_seq = s_seq + 1;

    // Every REPORT_US: the serial report (unless quiet), then new totals.
    if (ToUs((u64)(now - s_reportStart)) >= REPORT_US)
    {
        if (s_quiet) ResetReport(now);
        else Report(now);
    }
    return (int)outCount;
}

int CpuStats_Threads(CpuStatsThread *out, int max)
{
    if (out == 0 || max <= 0)
        return 0;
    for (int attempt = 0; attempt < 8; attempt++)
    {
        u32 before = s_seq;
        if (before & 1)
            continue;
        OSMemoryBarrier();
        int n = (int)s_outCount;
        if (n > max)
            n = max;
        if (n > 0)
            memcpy(out, s_out, n * sizeof(CpuStatsThread));
        OSMemoryBarrier();
        if (s_seq == before)
            return n;
    }
    return -1;
}

int CpuStats_Latest(u32 *out)
{
    if (out == 0)
        return -1;
    for (int attempt = 0; attempt < 8; attempt++)
    {
        u32 before = s_seq;
        if (before & 1)
            continue;
        OSMemoryBarrier();
        for (int i = 0; i < LATEST_WORDS; i++)
            out[i] = s_latest[i];
        OSMemoryBarrier();
        if (s_seq == before)
            return (int)(before >> 1);
    }
    return -1;
}

void CpuStats_SetQuiet(int quiet)
{
    s_quiet = quiet;
}

int rpl_entry(void *handle, int reason)
{
    OSReport("PLUGIN: CpuStats. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

}
