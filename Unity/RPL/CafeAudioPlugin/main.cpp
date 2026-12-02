#include <cstring>

#include <cafe/os.h>
#include <cafe/fs.h>
#include <cafe/ax.h>
#include <cafe/mem.h>

/*
CafeAudioPlugin: plays a song (and an optional second track, e.g. vocals) from the SD card or memory as AX voices,
next to Unity's audio. C# side: Assets/WiiU/Runtime/CafeAudio.cs.

Why: Unity mixes runtime clips (WavStream, M4aLoader) in FMOD's software mixer, which can't send one source to the
GamePad (Unity's Wii U manual: GCADPCM is "the only format supported on GamePad"). AX itself mixes any voice to any
device (AXSetVoiceDeviceMix), whatever its format, so the song plays here as PCM16 voices with its own TV and GamePad
volumes. Unity's player uses the same AX (sndcore2), so this shares it with FMOD.

Unity keeps a silent clip of the same length on an AudioSource (CafeAudio.cs, a "clock clip"), so Unity's own play,
pause, volume and speaker routing keep working on that source. CafePlayer copies its volume and speakers here every
frame, and CafeSongSync makes these voices follow a game's song clock (ISongClock).

Layout
  Up to 2 tracks (0 = song, 1 = vocals), each mono or stereo: one AX voice per channel. All voices start in the same
  AX frame and share one rate, so the channels and tracks stay sample-locked.
  Each channel's voice loops over a ring of RING frames (PCM16, big-endian). Source frame f is at ring index
  f % RING. The feeder thread (core 2) keeps the ring filled ahead of the play position, from a WAV file on the SD
  card (FS, converted to PCM16) or from a decoded song in memory (an .m4a, decoded by M4aLoader).
  The AX app frame callback (every 3 ms, AX's I/O thread on the core AX runs on) does every AX call: start, stop,
  mix, rate, and the play position from the voices' current offsets. C# only queues requests.

Plugin functions (all on Unity's main thread):

int    CafeAudio_Init()                          ~ 0 on success (AX not started -1, memory -2, FS -3, thread -4, callback -5). Once.
int    CafeAudio_OpenWav(track, pathUtf8, dataOffset, frames, channels, rate, bits, format, blockAlign)
                                                 ~ format 1 = PCM (8/16/24/32 bit), 3 = float (32 bit). 0 on success.
void*  CafeAudio_OpenMemory(track, frames, channels, rate)
                                                 ~ the track's buffer (frames x channels s16, interleaved, native order) for
                                                   the caller to fill; NULL when it can't be allocated.
void   CafeAudio_CloseAll()                      ~ stops, frees the voices, closes the files and frees the memory.
void   CafeAudio_PlayAt(position, delay)         ~ seconds: plays from `position` once `delay` seconds have passed.
void   CafeAudio_SetLoop(start, end)            ~ seconds [start, end) repeat from the next PlayAt (end <= start: off).
void   CafeAudio_Stop()
void   CafeAudio_SetMix(track, volume, tv, drc)  ~ volume 0..1 (and above), tv / drc 0 or 1.
void   CafeAudio_SetRate(rate)                   ~ playback speed factor for sync (1 = normal).
int    CafeAudio_GetState()                      ~ 0 stopped, 1 starting, 2 playing.
double CafeAudio_GetPosition()                   ~ seconds of track 0, -1 when not playing.
int    CafeAudio_GetStats(int* out, int count)   ~ see the end of this file.
*/

#define MAX_TRACKS   2
#define MAX_CH       2
#define RING         65536      // frames per channel ring (~1.4 s at 44.1/48 kHz)
#define CHUNK        4096       // frames per read
#define MARGIN       4096       // the feeder stays this far behind the play position (in ring terms)
#define PREFILL      16384      // frames ready before a start (~0.35 s)
#define FEEDER_PRIO  18         // below FMOD / AX (0-14) and Unity's main thread (16), above worker threads at 20
#define STACK_SIZE   (16 * 1024)

enum { KIND_NONE = 0, KIND_WAV = 1, KIND_MEM = 2 };
enum { STATE_STOPPED = 0, STATE_STARTING = 1, STATE_PLAYING = 2 };

struct Track
{
    int open, kind, channels, rate, bits, format, blockAlign;
    u32 frames;
    u32 dataOffset;
    FSFileHandle file;
    s16* mem;

    s16* ring[MAX_CH];
    AXVPB* voice[MAX_CH];
    volatile int dropped[MAX_CH];

    // under s_lock
    s64 startFrame;
    s64 writeFrame;          // frames [.., writeFrame) are in the ring
    s64 playFrame;
    u32 lastOffset;
    int starved;
    float volume, tv, drc;
    int mixDirty;
    // CafeAudio_SetLoop: source frames [loopStart, loopEnd) repeat (loopEnd <= loopStart = no loop). The ring and
    // playFrame count "stream" frames, which keep going up; Map turns one into the source frame it plays.
    s64 loopStart, loopEnd;
    int failed;              // a read failed (the SD card was taken out): no more reads, silence, until reopened
};

static inline int Looping(const Track* t) { return t->loopEnd > t->loopStart; }

static inline s64 Map(const Track* t, s64 f)
{
    if (!Looping(t) || f < t->loopEnd) return f;
    return t->loopStart + (f - t->loopStart) % (t->loopEnd - t->loopStart);
}

static Track s_tracks[MAX_TRACKS];

static OSMutex s_lock;       // the fields shared by C#, the feeder and the AX callback (the callback only tries it)
static OSMutex s_feedLock;   // held by the feeder for a fill pass; open / close wait for it

static int    s_inited = 0;
static int    s_ringsReady = 0;  // CafeAudio_Init steps already done, so a retry after a failure doesn't redo them
static int    s_fsReady = 0;
static int    s_threadReady = 0;
static u32    s_renderRate = 48000;
static int    s_state = STATE_STOPPED;
static u32    s_gen = 0;         // bumped by every PlayAt / Stop / CloseAll
static u32    s_feedGen = 0;     // the gen the feeder filled the rings for
static OSTime s_startTime = 0;
static float  s_rate = 1.0f;
static int    s_rateDirty = 0;
static int    s_running = 0;     // voices are in RUN state
static int    s_freeReq = 0;
static volatile int s_freeAck = 0;
static OSTime s_lastCallback = 0;

// stats
static u32 s_starts = 0, s_underruns = 0, s_drops = 0, s_lateUs = 0, s_acquireFails = 0, s_readErrors = 0;

static FSClient   s_client __attribute__((aligned(64)));
static FSCmdBlock s_block  __attribute__((aligned(64)));
static u8 s_io[CHUNK * MAX_CH * 4] __attribute__((aligned(64)));   // one chunk of file bytes (stereo float at most)

static OSThread s_thread __attribute__((aligned(8)));
static u8 s_stack[STACK_SIZE] __attribute__((aligned(8)));

extern "C" {

int rpl_entry(void* handle, int reason)
{
    OSReport("PLUGIN: CafeAudio. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

// ------------------------------------------------------------------ memory

static int SamePage(void* p, u32 size)
{
    u32 a = (u32)p;
    return (a >> 29) == ((a + size - 1) >> 29);   // AX: a voice's samples must stay inside one 512 MB page
}

static s16* AllocRing()
{
    u32 bytes = RING * sizeof(s16);
    void* p = MEMAllocFromDefaultHeapEx(bytes, 64);
    if (p != NULL && !SamePage(p, bytes))
    {
        void* again = MEMAllocFromDefaultHeapEx(bytes, 64);   // keep the first so this can't land on it again
        MEMFreeToDefaultHeap(p);
        p = again;
        if (p != NULL && !SamePage(p, bytes)) { MEMFreeToDefaultHeap(p); p = NULL; }
    }
    if (p != NULL)
    {
        std::memset(p, 0, bytes);
        DCFlushRange(p, bytes);
    }
    return (s16*)p;
}

static void FreeRings()
{
    for (int i = 0; i < MAX_TRACKS; i++)
        for (int c = 0; c < MAX_CH; c++)
            if (s_tracks[i].ring[c] != NULL)
            {
                MEMFreeToDefaultHeap(s_tracks[i].ring[c]);
                s_tracks[i].ring[c] = NULL;
            }
}

// ------------------------------------------------------------------ AX side (frame callback only)

static void DropCallback(void* p)
{
    for (int t = 0; t < MAX_TRACKS; t++)
        for (int c = 0; c < MAX_CH; c++)
            if (s_tracks[t].voice[c] == (AXVPB*)p) s_tracks[t].dropped[c] = 1;
}

static u16 Vol(float v)
{
    if (v <= 0.0f) return 0;
    float x = v * 32768.0f + 0.5f;
    return x >= 65535.0f ? (u16)65535 : (u16)x;
}

static void ApplyMix(Track* t)
{
    t->mixDirty = 0;
    for (int c = 0; c < t->channels; c++)
    {
        AXVPB* v = t->voice[c];
        if (v == NULL) continue;
        AXPBVE ve;
        ve.currentVolume = Vol(t->volume);
        ve.currentDelta = 0;
        AXSetVoiceVe(v, &ve);

        AXPBCHMIX tv[AX_MAX_NUM_TV_CHS];
        AXPBCHMIX drc[AX_MAX_NUM_DRC_CHS];
        std::memset(tv, 0, sizeof(tv));
        std::memset(drc, 0, sizeof(drc));
        // Mono: both speakers at -3 dB (a centred mono source); stereo: left voice left, right voice right.
        u16 tvGain = Vol(t->tv * (t->channels == 1 ? 0.7071f : 1.0f));
        u16 drcGain = Vol(t->drc * (t->channels == 1 ? 0.7071f : 1.0f));
        if (t->channels == 1)
        {
            tv[AX_CH_LEFT].bus[AX_MAIN_BUS].vol = tv[AX_CH_RIGHT].bus[AX_MAIN_BUS].vol = tvGain;
            drc[AX_CH_LEFT].bus[AX_MAIN_BUS].vol = drc[AX_CH_RIGHT].bus[AX_MAIN_BUS].vol = drcGain;
        }
        else
        {
            int ch = c == 0 ? AX_CH_LEFT : AX_CH_RIGHT;
            tv[ch].bus[AX_MAIN_BUS].vol = tvGain;
            drc[ch].bus[AX_MAIN_BUS].vol = drcGain;
        }
        AXSetVoiceDeviceMix(v, AX_DEVICE_TV, AX_TV_ID0, tv);
        AXSetVoiceDeviceMix(v, AX_DEVICE_DRC, AX_DRC_ID0, drc);
    }
}

static void ApplyRate(Track* t)
{
    float ratio = (float)t->rate / (float)s_renderRate * s_rate;
    for (int c = 0; c < t->channels; c++)
        if (t->voice[c] != NULL) AXSetVoiceSrcRatio(t->voice[c], ratio);
}

static void StopVoices()
{
    for (int i = 0; i < MAX_TRACKS; i++)
        for (int c = 0; c < MAX_CH; c++)
            if (s_tracks[i].voice[c] != NULL) AXSetVoiceState(s_tracks[i].voice[c], AX_PB_STATE_STOP);
    s_running = 0;
}

static void FreeVoices()
{
    for (int i = 0; i < MAX_TRACKS; i++)
        for (int c = 0; c < MAX_CH; c++)
        {
            Track* t = &s_tracks[i];
            if (t->voice[c] == NULL) continue;
            AXSetVoiceState(t->voice[c], AX_PB_STATE_STOP);
            AXFreeVoice(t->voice[c]);
            t->voice[c] = NULL;
        }
    s_running = 0;
}

static int Ready()
{
    if (s_feedGen != s_gen) return 0;
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (!t->open) continue;
        s64 need = t->startFrame + PREFILL;
        s64 end = (s64)t->frames;
        if (!Looping(t) && need > end) need = end > t->startFrame ? end : t->startFrame + 1;
        if (t->writeFrame < need) return 0;
    }
    return 1;
}

static void StartVoices(OSTime now)
{
    double late = (double)OSTicksToMicroseconds(now - s_startTime) / 1000000.0;
    s_lateUs = (u32)(late * 1000000.0);

    // Voices first (all of them, or none start).
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (!t->open) continue;
        for (int c = 0; c < t->channels; c++)
        {
            if (t->voice[c] != NULL) continue;
            t->dropped[c] = 0;
            t->voice[c] = AXAcquireVoice(AX_PRIORITY_NODROP, DropCallback, 0);
            if (t->voice[c] == NULL)
            {
                s_acquireFails++;
                s_state = STATE_STOPPED;
                return;
            }
        }
    }

    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (!t->open) continue;
        s64 f0 = t->startFrame + (s64)(late * t->rate);
        if (f0 > t->writeFrame - 256) f0 = t->writeFrame - 256;   // started very late: as far as the ring has
        if (f0 < t->startFrame) f0 = t->startFrame;
        u32 offset = (u32)(f0 % RING);
        for (int c = 0; c < t->channels; c++)
        {
            AXVPB* v = t->voice[c];
            AXSetVoiceState(v, AX_PB_STATE_STOP);
            AXSetVoiceType(v, AX_PB_TYPE_NORMAL);
            AXPBOFFSET o;
            o.format = AX_PB_FORMAT_PCM16;
            o.loopFlag = AXPBADDR_LOOP_ON;
            o.loopOffset = 0;
            o.endOffset = RING - 1;
            o.currentOffset = offset;
            o.samples = t->ring[c];
            AXSetVoiceOffsets(v, &o);
            AXSetVoiceSrcType(v, AX_SRC_TYPE_4TAP_16K);
        }
        ApplyRate(t);
        ApplyMix(t);
        t->playFrame = f0;
        t->lastOffset = offset;
        t->starved = 0;
    }

    // Same AX frame for every voice: the channels and tracks start on the same sample.
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (!t->open) continue;
        for (int c = 0; c < t->channels; c++) AXSetVoiceState(t->voice[c], AX_PB_STATE_RUN);
    }
    s_running = 1;
    s_state = STATE_PLAYING;
    s_starts++;
}

static void UpdatePositions()
{
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (!t->open || t->voice[0] == NULL) continue;
        AXPBOFFSET o;
        AXGetVoiceOffsets(t->voice[0], &o);
        u32 cur = o.currentOffset % RING;
        u32 delta = (cur + RING - t->lastOffset) % RING;
        t->lastOffset = cur;
        t->playFrame += delta;
        // The play position caught up with the feeder: the voice plays what the ring had before (an SD card stall).
        int starved = t->playFrame + 256 > t->writeFrame && (Looping(t) || t->playFrame < (s64)t->frames);
        if (starved && !t->starved) s_underruns++;
        t->starved = starved;
    }
}

static void FrameCallback(void)
{
    OSTime now = OSGetTime();
    int lost = 0;
    for (int i = 0; i < MAX_TRACKS; i++)
        for (int c = 0; c < MAX_CH; c++)
            if (s_tracks[i].dropped[c])
            {
                s_tracks[i].dropped[c] = 0;
                s_tracks[i].voice[c] = NULL;   // AX frees it after the drop callback
                s_drops++;
                lost = 1;
            }

    if (!OSTryLockMutex(&s_lock)) return;   // C# is changing something: next frame (3 ms)

    if (s_freeReq)
    {
        FreeVoices();
        s_freeReq = 0;
        s_freeAck = 1;
        s_state = STATE_STOPPED;
        OSUnlockMutex(&s_lock);
        return;
    }

    if (lost && s_state == STATE_PLAYING) s_state = STATE_STOPPED;   // CafeSongSync starts it again
    if (s_running && s_state != STATE_PLAYING) StopVoices();
    if (s_state == STATE_STARTING && now >= s_startTime && Ready()) StartVoices(now);

    if (s_state == STATE_PLAYING)
    {
        UpdatePositions();
        for (int i = 0; i < MAX_TRACKS; i++)
        {
            Track* t = &s_tracks[i];
            if (!t->open) continue;
            if (t->mixDirty) ApplyMix(t);
            if (s_rateDirty) ApplyRate(t);
        }
        s_rateDirty = 0;
    }
    s_lastCallback = now;
    OSUnlockMutex(&s_lock);
}

// ------------------------------------------------------------------ feeder (core 2)

static inline s16 Le16(const u8* p) { return (s16)(p[0] | (p[1] << 8)); }

// Source frames [f, f + n) into the ring from `index` (n never crosses the ring's end or the loop's end).
static void FillSource(Track* t, u32 index, s64 f, int n)
{
    int have = 0;
    if (f < (s64)t->frames)
    {
        s64 left = (s64)t->frames - f;
        have = left < n ? (int)left : n;
    }
    if (t->failed) have = 0;   // silence instead of what the ring held

    if (t->kind == KIND_MEM)
    {
        const s16* src = t->mem + (u32)f * t->channels;
        for (int c = 0; c < t->channels; c++)
        {
            s16* dst = t->ring[c] + index;
            for (int k = 0; k < have; k++) dst[k] = src[k * t->channels + c];
        }
    }
    else if (have > 0)
    {
        u32 bytes = (u32)have * t->blockAlign;
        FSStatus r = FSReadFileWithPos(&s_client, &s_block, s_io, 1, bytes, t->dataOffset + (u32)f * t->blockAlign,
                                       t->file, 0, FS_RET_ALL_ERROR);
        int got = r > 0 ? (int)((u32)r / t->blockAlign) : 0;
        if (r < 0)
        {
            // One error, then quiet: retrying every millisecond would flood the log with MEDIA NOT READY while the card
            // is out. C# sees it in the stats (CafeAudio.ReadFailed) and closes the track.
            s_readErrors++;
            t->failed = 1;
            OSReport("PLUGIN: CafeAudio read failed %d, no more reads from this file\n", (int)r);
        }
        int step = t->bits / 8;
        for (int c = 0; c < t->channels; c++)
        {
            s16* dst = t->ring[c] + index;
            const u8* p = s_io + c * step;
            for (int k = 0; k < got; k++, p += t->blockAlign)
            {
                s16 s;
                if (t->format == 3)
                {
                    u32 u = (u32)p[0] | ((u32)p[1] << 8) | ((u32)p[2] << 16) | ((u32)p[3] << 24);
                    float x;
                    std::memcpy(&x, &u, 4);
                    x *= 32767.0f;
                    s = x >= 32767.0f ? (s16)32767 : x <= -32768.0f ? (s16)-32768 : (s16)x;
                }
                else if (t->bits == 16) s = Le16(p);
                else if (t->bits == 24) s = Le16(p + 1);
                else if (t->bits == 32) s = Le16(p + 2);
                else s = (s16)(((int)p[0] - 128) << 8);
                dst[k] = s;
            }
            for (int k = got; k < have; k++) dst[k] = 0;
        }
    }

    // Past the end: silence.
    for (int c = 0; c < t->channels; c++)
    {
        s16* dst = t->ring[c] + index;
        for (int k = have; k < n; k++) dst[k] = 0;
        DCFlushRange(dst, (u32)n * sizeof(s16));
    }
}

// Stream frames [f, f + n) into the ring (n never crosses the ring's end), split where the loop jumps back.
static void Fill(Track* t, s64 f, int n)
{
    u32 index = (u32)(f % RING);
    while (n > 0)
    {
        s64 src = Map(t, f);
        int piece = n;
        if (Looping(t) && src + piece > t->loopEnd) piece = (int)(t->loopEnd - src);
        FillSource(t, index, src, piece);
        f += piece;
        index += (u32)piece;
        n -= piece;
    }
}

static int FeederMain(int, void*)
{
    for (;;)
    {
        int worked = 0;
        OSLockMutex(&s_feedLock);

        OSLockMutex(&s_lock);
        u32 gen = s_gen;
        int state = s_state;
        s64 base[MAX_TRACKS], write[MAX_TRACKS];
        for (int i = 0; i < MAX_TRACKS; i++)
        {
            Track* t = &s_tracks[i];
            if (s_feedGen != gen) t->writeFrame = t->startFrame;   // a new start: the ring is filled from there
            base[i] = state == STATE_PLAYING ? t->playFrame : t->startFrame;
            write[i] = t->writeFrame;
        }
        s_feedGen = gen;
        OSUnlockMutex(&s_lock);

        if (state != STATE_STOPPED)
        {
            for (int i = 0; i < MAX_TRACKS; i++)
            {
                Track* t = &s_tracks[i];
                if (!t->open) continue;
                s64 target = base[i] + RING - MARGIN;
                s64 w = write[i];
                if (w < base[i]) w = base[i];   // fell behind (a long stall): skip to the play position
                while (w < target)
                {
                    s64 n = target - w;
                    if (n > CHUNK) n = CHUNK;
                    s64 toEnd = RING - (w % RING);
                    if (n > toEnd) n = toEnd;
                    Fill(t, w, (int)n);
                    w += n;
                    worked = 1;

                    OSLockMutex(&s_lock);
                    int same = s_gen == gen;
                    if (same) t->writeFrame = w;
                    OSUnlockMutex(&s_lock);
                    if (!same) break;
                }
            }
        }

        OSUnlockMutex(&s_feedLock);
        OSSleepMilliseconds(worked ? 1 : 4);
    }
    return 0;
}

// ------------------------------------------------------------------ exports

int CafeAudio_Init()
{
    if (s_inited) return 0;
    if (!AXIsInit()) return -1;
    s_renderRate = AXGetInputSamplesPerSec();
    if (s_renderRate == 0) s_renderRate = 48000;

    // Each step runs once: after a failure, a later call carries on from the step that failed.
    if (!s_ringsReady)
    {
        std::memset(s_tracks, 0, sizeof(s_tracks));
        for (int i = 0; i < MAX_TRACKS; i++)
            for (int c = 0; c < MAX_CH; c++)
            {
                s_tracks[i].ring[c] = AllocRing();
                if (s_tracks[i].ring[c] == NULL) { FreeRings(); return -2; }
            }
        OSInitMutex(&s_lock);
        OSInitMutex(&s_feedLock);
        s_ringsReady = 1;
    }

    if (!s_fsReady)
    {
        FSInit();
        if (FSAddClient(&s_client, FS_RET_NO_ERROR) != FS_STATUS_OK) return -3;
        FSInitCmdBlock(&s_block);
        s_fsReady = 1;
    }

    if (!s_threadReady)
    {
        if (!OSCreateThread(&s_thread, FeederMain, 0, NULL, s_stack + STACK_SIZE, STACK_SIZE, FEEDER_PRIO,
                            OS_THREAD_ATTR_AFFINITY_CORE2 | OS_THREAD_ATTR_DETACH))
            return -4;
        OSSetThreadName(&s_thread, "CafeAudio feeder");
        OSResumeThread(&s_thread);
        s_threadReady = 1;
    }

    if (AXRegisterAppFrameCallback(FrameCallback) != AXPB_ERROR_NONE) return -5;

    s_inited = 1;
    OSReport("PLUGIN: CafeAudio ready, AX renders at %u Hz, feeder on core 2 prio %d\n", s_renderRate, FEEDER_PRIO);
    return 0;
}

static Track* Closed(int track)
{
    if (!s_inited || track < 0 || track >= MAX_TRACKS) return NULL;
    Track* t = &s_tracks[track];
    return t->open ? NULL : t;
}

int CafeAudio_OpenWav(int track, const char* path, u32 dataOffset, u32 frames, int channels, int rate, int bits, int format,
                      int blockAlign)
{
    Track* t = Closed(track);
    if (t == NULL) return -1;
    if (path == NULL) return -2;
    if (channels < 1 || channels > MAX_CH || rate <= 0 || frames == 0) return -2;
    if (format == 3 ? bits != 32 : (format != 1 || (bits != 8 && bits != 16 && bits != 24 && bits != 32))) return -3;
    if (blockAlign < channels * bits / 8 || blockAlign > MAX_CH * 4) return -4;

    OSLockMutex(&s_feedLock);   // the FS client is the feeder's between passes
    FSFileHandle file;
    FSStatus st = FSOpenFile(&s_client, &s_block, path, "r", &file, FS_RET_ALL_ERROR);
    if (st == FS_STATUS_OK)
    {
        OSLockMutex(&s_lock);
        t->kind = KIND_WAV;
        t->file = file;
        t->dataOffset = dataOffset;
        t->frames = frames;
        t->channels = channels;
        t->rate = rate;
        t->bits = bits;
        t->format = format;
        t->blockAlign = blockAlign;   // the file's (may be padded past channels x bytes)
        t->volume = 1.0f; t->tv = 1.0f; t->drc = 0.0f; t->mixDirty = 1;
        t->startFrame = t->writeFrame = t->playFrame = 0;
        t->loopStart = t->loopEnd = 0;
        t->failed = 0;
        t->open = 1;
        OSUnlockMutex(&s_lock);
    }
    OSUnlockMutex(&s_feedLock);
    if (st != FS_STATUS_OK) OSReport("PLUGIN: CafeAudio FSOpenFile %s failed %d\n", path, st);
    return st == FS_STATUS_OK ? 0 : (int)st;
}

void* CafeAudio_OpenMemory(int track, u32 frames, int channels, int rate)
{
    Track* t = Closed(track);
    if (t == NULL || channels < 1 || channels > MAX_CH || rate <= 0 || frames == 0) return NULL;
    if (frames > 0x7FFFFFFFu / (u32)(channels * sizeof(s16))) return NULL;   // the byte size would overflow
    void* mem = MEMAllocFromDefaultHeapEx(frames * channels * sizeof(s16), 64);
    if (mem == NULL) return NULL;
    std::memset(mem, 0, frames * channels * sizeof(s16));

    OSLockMutex(&s_feedLock);
    OSLockMutex(&s_lock);
    t->kind = KIND_MEM;
    t->mem = (s16*)mem;
    t->frames = frames;
    t->channels = channels;
    t->rate = rate;
    t->bits = 16;
    t->format = 1;
    t->blockAlign = channels * 2;
    t->volume = 1.0f; t->tv = 1.0f; t->drc = 0.0f; t->mixDirty = 1;
    t->startFrame = t->writeFrame = t->playFrame = 0;
    t->loopStart = t->loopEnd = 0;
    t->failed = 0;
    t->open = 1;
    OSUnlockMutex(&s_lock);
    OSUnlockMutex(&s_feedLock);
    return mem;
}

void CafeAudio_CloseAll()
{
    if (!s_inited) return;
    OSLockMutex(&s_lock);
    s_gen++;
    s_state = STATE_STOPPED;
    s_freeAck = 0;
    s_freeReq = 1;
    OSUnlockMutex(&s_lock);
    // The voices are freed in the AX callback (it may still be reading the rings): wait for it, at most 100 ms.
    for (int i = 0; i < 100 && !s_freeAck; i++) OSSleepMilliseconds(1);

    OSLockMutex(&s_feedLock);
    OSLockMutex(&s_lock);
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (!t->open) continue;
        if (t->kind == KIND_WAV) FSCloseFile(&s_client, &s_block, t->file, FS_RET_ALL_ERROR);
        if (t->mem != NULL) MEMFreeToDefaultHeap(t->mem);
        t->mem = NULL;
        t->open = 0;
        t->kind = KIND_NONE;
    }
    OSUnlockMutex(&s_lock);
    OSUnlockMutex(&s_feedLock);
}

void CafeAudio_PlayAt(double position, double delay)
{
    if (!s_inited) return;
    if (position < 0.0) { delay -= position; position = 0.0; }
    if (delay < 0.0) delay = 0.0;
    OSLockMutex(&s_lock);
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        if (t->open) t->startFrame = (s64)(position * t->rate + 0.5);
    }
    s_startTime = OSGetTime() + OSMicrosecondsToTicks((OSTime)(delay * 1000000.0));
    s_gen++;
    s_state = STATE_STARTING;
    OSUnlockMutex(&s_lock);
}

// Seconds [start, end) of every open track repeat from the next PlayAt on (end <= start: no loop). Call before PlayAt.
void CafeAudio_SetLoop(double start, double end)
{
    if (!s_inited) return;
    OSLockMutex(&s_feedLock);   // the feeder maps frames with the loop
    OSLockMutex(&s_lock);
    for (int i = 0; i < MAX_TRACKS; i++)
    {
        Track* t = &s_tracks[i];
        t->loopStart = t->loopEnd = 0;
        if (!t->open || end <= start) continue;
        s64 a = (s64)(start * t->rate + 0.5), b = (s64)(end * t->rate + 0.5);
        if (a < 0) a = 0;
        if (b > (s64)t->frames) b = (s64)t->frames;
        if (b - a >= 1024) { t->loopStart = a; t->loopEnd = b; }
    }
    s_gen++;                    // what is in the rings was filled without it
    s_state = STATE_STOPPED;
    OSUnlockMutex(&s_lock);
    OSUnlockMutex(&s_feedLock);
}

void CafeAudio_Stop()
{
    if (!s_inited) return;
    OSLockMutex(&s_lock);
    s_gen++;
    s_state = STATE_STOPPED;
    OSUnlockMutex(&s_lock);
}

void CafeAudio_SetMix(int track, float volume, float tv, float drc)
{
    if (!s_inited || track < 0 || track >= MAX_TRACKS) return;
    Track* t = &s_tracks[track];
    OSLockMutex(&s_lock);
    if (t->volume != volume || t->tv != tv || t->drc != drc)
    {
        t->volume = volume;
        t->tv = tv;
        t->drc = drc;
        t->mixDirty = 1;
    }
    OSUnlockMutex(&s_lock);
}

void CafeAudio_SetRate(float rate)
{
    if (!s_inited) return;
    OSLockMutex(&s_lock);
    if (rate != s_rate) { s_rate = rate; s_rateDirty = 1; }
    OSUnlockMutex(&s_lock);
}

int CafeAudio_GetState()
{
    return s_inited ? s_state : STATE_STOPPED;
}

double CafeAudio_GetPosition()
{
    if (!s_inited) return -1.0;
    double pos = -1.0;
    OSLockMutex(&s_lock);
    Track* t = &s_tracks[0];
    if (s_state == STATE_PLAYING && t->open && t->rate > 0)
    {
        // Plus the time since the last AX frame (at most ~3 ms), so the reading doesn't step.
        double since = (double)OSTicksToMicroseconds(OSGetTime() - s_lastCallback) / 1000000.0;
        if (since > 0.01) since = 0.01;
        pos = (double)Map(t, t->playFrame) / t->rate + since * s_rate;
    }
    OSUnlockMutex(&s_lock);
    return pos;
}

// out[0] state, [1] AX render rate, [2] starts, [3] underruns, [4] dropped voices, [5] voice acquire failures,
// [6] read errors, [7] how late the last start was (us), [8] frames buffered ahead of track 0's play position.
int CafeAudio_GetStats(int* out, int count)
{
    if (out == NULL || count <= 0 || !s_inited) return 0;   // s_lock exists only after CafeAudio_Init
    int v[9];
    OSLockMutex(&s_lock);
    v[0] = s_state; v[1] = (int)s_renderRate; v[2] = (int)s_starts; v[3] = (int)s_underruns; v[4] = (int)s_drops;
    v[5] = (int)s_acquireFails; v[6] = (int)s_readErrors; v[7] = (int)s_lateUs;
    v[8] = s_tracks[0].open ? (int)(s_tracks[0].writeFrame - s_tracks[0].playFrame) : 0;
    OSUnlockMutex(&s_lock);
    int n = count < 9 ? count : 9;
    for (int i = 0; i < n; i++) out[i] = v[i];
    return n;
}

}
