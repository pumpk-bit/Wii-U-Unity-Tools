#include <cstring>

#include <cafe/os.h>
#include <cafe/h264.h>

/*
H.264 decoding for SdVideoPlayer (Assets/WiiU/Runtime/SdVideoPlayer.cs), on the Wii U hardware decoder.

C# demuxes the MP4 and passes one frame of Annex B data at a time. All memory comes from C#
(Unity's heap), since Unity leaves only a few MB for the OS default heap.

Frame buffers move through: free -> decoding (owned by the decoder) -> ready (decoded, display
order) -> displayed (being uploaded by C#) -> free. The decoder holds 5 frames for reordering,
so the pool needs at least 6 plus what C# keeps queued.

Plugin functions:

int  SdVideo_MemoryRequirement(profile, level, width, height, info[4]) ~ info = workSize, frameSize, pitch, alignedHeight
int  SdVideo_CheckMemory(ptr, size)       ~ 0 if the decoder can use this block (no 256 MB boundary crossing)
int  SdVideo_Open(work, workSize, frames, frameCount, width, height) ~ 0 on success
int  SdVideo_Decode(bitstream, length, pts) ~ H264DECExecute result, or -2 if no free frame (retry later)
int  SdVideo_EndOfStream()                ~ flushes frames still held by the decoder
int  SdVideo_AcquireFrame(time, info[8], &y, &uv, &pts) ~ 1 if a new frame is due, 0 otherwise
void SdVideo_GetStats(stats[8])
void SdVideo_Close()
*/

extern "C" {

#define SDVIDEO_MAX_FRAMES 32

enum FrameState { FRAME_FREE, FRAME_DECODING, FRAME_READY, FRAME_DISPLAYED };

struct VideoFrame
{
    u8*    mem;
    int    state;
    double pts;
};

static void*      s_work;
static VideoFrame s_frames[SDVIDEO_MAX_FRAMES];
static int        s_frameCount;
static u32        s_frameSize;
static int        s_pitch, s_alignedHeight, s_width, s_height;
static int        s_crop[4];            // left, right, top, bottom
static int        s_ready[SDVIDEO_MAX_FRAMES];
static int        s_readyCount;
static int        s_displayed = -1;
static int        s_open;
static int        s_ended;
static OSMutex    s_mutex;
static int        s_mutexReady;         // s_mutex is initialised (SdVideo_GetStats may run before the first open)

static int s_statDecoded, s_statOutput, s_statDropped, s_statLastExec, s_statLastError;

static void InitMutex()
{
    if (s_mutexReady) return;
    OSInitMutex(&s_mutex);
    s_mutexReady = 1;
}

static int AlignedHeight(int h)
{
    return (h + 15) & ~15;
}

static int FindFrame(const void* p)
{
    for (int i = 0; i < s_frameCount; i++)
        if (s_frames[i].mem == p)
            return i;
    return -1;
}

// Called by the decoder inside H264DECExecute / H264DECEnd, on the decoding thread.
static int OutputCallback(void* ptr)
{
    H264DECOutput* out = (H264DECOutput*)ptr;
    OSLockMutex(&s_mutex);
    for (int i = 0; i < out->FmCnt; i++)
    {
        H264DECResult* r = out->DecResPtr[i];
        int idx = FindFrame(r->Result);
        if (idx < 0 || s_readyCount >= SDVIDEO_MAX_FRAMES)
            continue;

        s_frames[idx].pts = r->TimeStamp;
        s_frames[idx].state = FRAME_READY;
        s_ready[s_readyCount++] = idx;

        s_width = r->ResultWidth;
        s_height = r->ResultHeight;
        if (r->NextLine > 0)
            s_pitch = r->NextLine;
        if (r->CropEnableFlag)
        {
            s_crop[0] = r->LeftCrop;
            s_crop[1] = r->RightCrop;
            s_crop[2] = r->TopCrop;
            s_crop[3] = r->BottomCrop;
        }
        s_statOutput++;
    }
    OSUnlockMutex(&s_mutex);
    return 0;
}

int SdVideo_MemoryRequirement(int profile, int level, int width, int height, int* info)
{
    if (info == NULL)
        return -1;
    s32 workSize = 0;
    s32 r = H264DECMemoryRequirement(profile, level, width, height, &workSize);
    int pitch = H264DEC_ALIGN_PITCH_IN_PIXELS(width);
    int ah = AlignedHeight(height);
    info[0] = workSize;
    info[1] = pitch * ah * 3 / 2;
    info[2] = pitch;
    info[3] = ah;
    return r;
}

int SdVideo_CheckMemory(void* ptr, int size)
{
    return H264DECCheckMemSegmentation(ptr, (u32)size);
}

int SdVideo_Open(void* work, int workSize, void** frames, int frameCount, int width, int height)
{
    if (s_open)
        return -1;
    if (frameCount < 6 || frameCount > SDVIDEO_MAX_FRAMES || work == NULL || frames == NULL)
        return -3;

    InitMutex();
    s_work = work;
    s_frameCount = frameCount;
    s_pitch = H264DEC_ALIGN_PITCH_IN_PIXELS(width);
    s_alignedHeight = AlignedHeight(height);
    s_frameSize = (u32)(s_pitch * s_alignedHeight * 3 / 2);
    s_width = width;
    s_height = height;
    std::memset(s_crop, 0, sizeof(s_crop));
    s_readyCount = 0;
    s_displayed = -1;
    s_statDecoded = s_statOutput = s_statDropped = s_statLastExec = s_statLastError = 0;

    for (int i = 0; i < frameCount; i++)
    {
        s_frames[i].mem = (u8*)frames[i];
        s_frames[i].state = FRAME_FREE;
        s_frames[i].pts = 0;
        if (frames[i] == NULL || ((u32)frames[i] & (H264DEC_BUFFER_ALIGNMENT - 1)) != 0)
        {
            s_frameCount = 0;
            return -4;
        }
    }

    s32 r = H264DECInitParam(workSize, work);
    if (r == 0)
        r = H264DECSetParam(work, H264DEC_PARAM_ID_FPTR_OUTPUT, (void*)OutputCallback);
    if (r == 0)
    {
        u8 mode = BUFFERING_OUTPUT_PER_FRAME;
        r = H264DECSetParam(work, H264DEC_PARAM_ID_OUTPUT_PER_FRAME, &mode);
    }
    if (r == 0)
    {
        r = H264DECOpen(work);
        if (r == 0)
        {
            r = H264DECBegin(work);
            if (r != 0)
                H264DECClose(work);   // opened but not begun: don't leave the decoder open
        }
    }

    if (r != 0)
    {
        s_frameCount = 0;
        OSReport("PLUGIN: SdVideo open failed 0x%08X\n", r);
        s_statLastError = r;
        return r;
    }

    s_open = 1;
    s_ended = 0;
    OSReport("PLUGIN: SdVideo open %dx%d pitch %d, %d frames of %u bytes, work %d bytes\n",
             width, height, s_pitch, frameCount, s_frameSize, workSize);
    return 0;
}

int SdVideo_Decode(void* bitstream, int length, double pts)
{
    if (!s_open)
        return -1;
    if (bitstream == NULL || length <= 0)
        return -3;

    int idx = -1;
    OSLockMutex(&s_mutex);
    for (int i = 0; i < s_frameCount; i++)
        if (s_frames[i].state == FRAME_FREE)
        {
            idx = i;
            s_frames[i].state = FRAME_DECODING;
            break;
        }
    OSUnlockMutex(&s_mutex);
    if (idx < 0)
        return -2;

    // C# wrote the bitstream through the CPU cache; the hardware reads memory directly.
    DCFlushRange(bitstream, (u32)length);

    s32 r = H264DECSetBitstream(s_work, (const u8*)bitstream, length, pts);
    if (r != 0)
    {
        OSLockMutex(&s_mutex);
        s_frames[idx].state = FRAME_FREE;
        s_statLastError = r;
        OSUnlockMutex(&s_mutex);
        return -3;
    }

    s32 e = H264DECExecute(s_work, s_frames[idx].mem);
    s_statDecoded++;
    s_statLastExec = e;
    if ((e & 0xFFFFFF00) != 0)
        s_statLastError = e & 0xFFFFFF00;

    // Not stored in frame memory: the buffer was not used, so it is free again.
    if (!(e & H264DEC_ERR_USE_FM))
    {
        OSLockMutex(&s_mutex);
        if (s_frames[idx].state == FRAME_DECODING)
            s_frames[idx].state = FRAME_FREE;
        OSUnlockMutex(&s_mutex);
    }
    return e;
}

int SdVideo_EndOfStream()
{
    if (!s_open || s_ended)
        return -1;
    s_ended = 1;
    return H264DECEnd(s_work);
}

int SdVideo_AcquireFrame(double time, int* info, void** y, void** uv, double* pts)
{
    if (!s_open || info == NULL || y == NULL || uv == NULL || pts == NULL)
        return 0;

    OSLockMutex(&s_mutex);
    // The ready queue is in display order: take the newest frame that is due, drop older ones.
    int pos = -1;
    for (int k = 0; k < s_readyCount; k++)
    {
        if (s_frames[s_ready[k]].pts <= time)
            pos = k;
        else
            break;
    }
    if (pos < 0)
    {
        OSUnlockMutex(&s_mutex);
        return 0;
    }

    for (int k = 0; k < pos; k++)
        s_frames[s_ready[k]].state = FRAME_FREE;
    s_statDropped += pos;

    int pick = s_ready[pos];
    for (int k = pos + 1; k < s_readyCount; k++)
        s_ready[k - pos - 1] = s_ready[k];
    s_readyCount -= pos + 1;

    if (s_displayed >= 0)
        s_frames[s_displayed].state = FRAME_FREE;
    s_displayed = pick;
    s_frames[pick].state = FRAME_DISPLAYED;

    info[0] = s_pitch;
    info[1] = s_alignedHeight;
    info[2] = s_width;
    info[3] = s_height;
    info[4] = s_crop[0];
    info[5] = s_crop[1];
    info[6] = s_crop[2];
    info[7] = s_crop[3];
    u8* mem = s_frames[pick].mem;
    *pts = s_frames[pick].pts;
    OSUnlockMutex(&s_mutex);

    // The decoder wrote this frame by DMA; drop stale cache lines before the CPU copies it.
    DCInvalidateRange(mem, s_frameSize);
    *y = mem;
    *uv = mem + s_pitch * s_alignedHeight;
    return 1;
}

void SdVideo_GetStats(int* stats)
{
    if (stats == NULL)
        return;
    InitMutex();
    int freeCount = 0;
    OSLockMutex(&s_mutex);
    for (int i = 0; i < s_frameCount; i++)
        if (s_frames[i].state == FRAME_FREE)
            freeCount++;
    stats[0] = s_statDecoded;
    stats[1] = s_statOutput;
    stats[2] = s_statDropped;
    stats[3] = s_readyCount;
    stats[4] = freeCount;
    stats[5] = s_statLastExec;
    stats[6] = s_statLastError;
    stats[7] = s_open;
    OSUnlockMutex(&s_mutex);
}

void SdVideo_Close()
{
    if (!s_open)
        return;
    if (!s_ended)
        H264DECEnd(s_work);
    H264DECClose(s_work);
    OSLockMutex(&s_mutex);   // the stats may be read from another thread
    s_open = 0;
    s_frameCount = 0;
    s_readyCount = 0;
    s_displayed = -1;
    OSUnlockMutex(&s_mutex);
}

}
