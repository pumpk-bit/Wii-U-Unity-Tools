#include <cstring>

#include <cafe/os.h>
#include <cafe/aacdec.h>

/*
AAC decoding for SdVideoPlayer's soundtrack and M4aLoader's .m4a files, using the SDK's HE-AAC decoder.
Single instance: one user at a time.

Input is raw AAC frames as stored in MP4 (no ADTS). The decoder has a 1-frame delay: Begin takes
frame 0, each Execute returns the previous frame, End returns the last one. Output is 16-bit PCM,
one buffer per channel, which these functions interleave into the caller's buffer.
All memory comes from C#.

Plugin functions:

int  SdAudio_MemoryRequirement(freqIndex, channels, &workSize)
int  SdAudio_Open(work, workSize, pcmMem, freqIndex, channels, heAac, firstFrame, firstLength) ~ 0 on success
                                         (-10 already open, -11 bad arguments, otherwise the decoder's error)
int  SdAudio_Decode(frame, length, out, capacityFrames, &outFreqIndex) ~ frames written (per channel), or < 0 on error
int  SdAudio_End(out, capacityFrames, &outFreqIndex) ~ frames written for the last frame
int  SdAudio_LastPcmBytes()                ~ PcmLength reported by the last decode (diagnostics)
void SdAudio_Close()

pcmMem must hold SDAUDIO_PCM_MEM_BYTES (2048 samples x 2 bytes x 6 channels).
*/

extern "C" {

#define SDAUDIO_MAX_SAMPLES (HEAACDEC_PCM_FRAME_LENGTH * 2)   // HE-AAC doubles the frame
#define SDAUDIO_PCM_MEM_BYTES (SDAUDIO_MAX_SAMPLES * 2 * HEAACDEC_MAX_CHANNEL_NUM)

static void* s_aacWork;
static int   s_aacOpen;
static int   s_aacChannels;
static int   s_aacFrameSamples;     // samples per channel per frame: 1024 (LC) or 2048 (HE)
static s16*  s_aacPcm[HEAACDEC_MAX_CHANNEL_NUM];
static int   s_aacLastBytes;

int SdAudio_MemoryRequirement(int freqIndex, int channels, int* workSize)
{
    if (workSize == NULL)
        return -10;
    HEAACDEC_AAC_INFO info;
    std::memset(&info, 0, sizeof(info));
    info.smpFreq = (u16)freqIndex;
    info.channel = (u16)channels;
    s32 size = 0;
    s32 r = HEAACDECMemoryRequirement(&info, &size);
    *workSize = size;
    return r;
}

int SdAudio_Open(void* work, int workSize, void* pcmMem, int freqIndex, int channels, int heAac,
                 void* firstFrame, int firstLength)
{
    if (s_aacOpen)
        return -10;
    // Interleave() reads one PCM buffer per channel from pcmMem, so the channel count must fit it.
    if (work == NULL || pcmMem == NULL || firstFrame == NULL || firstLength <= 0 ||
        channels < 1 || channels > HEAACDEC_MAX_CHANNEL_NUM)
        return -11;

    HEAACDEC_AAC_INFO info;
    std::memset(&info, 0, sizeof(info));
    info.smpFreq = (u16)freqIndex;
    info.channel = (u16)channels;

    s32 r = HEAACDECOpen(work, workSize, &info);
    if (r != HEAACDEC_RET_OK)
    {
        OSReport("PLUGIN: SdAudio open failed %d\n", r);
        return r;
    }

    for (int c = 0; c < HEAACDEC_MAX_CHANNEL_NUM; c++)
        s_aacPcm[c] = (s16*)pcmMem + c * SDAUDIO_MAX_SAMPLES;

    r = HEAACDECBegin(work, (u8*)firstFrame, (u16)firstLength);
    if (r != HEAACDEC_RET_OK)
    {
        OSReport("PLUGIN: SdAudio begin failed %d\n", r);
        HEAACDECClose(work);
        return r;
    }

    s_aacWork = work;
    s_aacChannels = channels;
    s_aacFrameSamples = heAac ? SDAUDIO_MAX_SAMPLES : HEAACDEC_PCM_FRAME_LENGTH;
    s_aacLastBytes = 0;
    s_aacOpen = 1;
    OSReport("PLUGIN: SdAudio open, freq index %d, %d ch, %s, work %d bytes\n",
             freqIndex, channels, heAac ? "HE-AAC" : "AAC-LC", workSize);
    return 0;
}

// The spec says PcmLength is "number of bytes of audio data"; accept it either per channel or in total.
static int Interleave(s16** pcm, u16 bytes, s16* out, int capacityFrames)
{
    s_aacLastBytes = bytes;
    int frames = bytes / 2;
    if (s_aacChannels > 1 && frames == s_aacFrameSamples * s_aacChannels)
        frames /= s_aacChannels;
    if (frames > SDAUDIO_MAX_SAMPLES)
        frames = SDAUDIO_MAX_SAMPLES;
    if (frames > capacityFrames)
        frames = capacityFrames;
    if (frames < 0)
        frames = 0;

    int ch = s_aacChannels;
    for (int i = 0; i < frames; i++)
        for (int c = 0; c < ch; c++)
            out[i * ch + c] = pcm[c][i];
    return frames;
}

int SdAudio_Decode(void* frame, int length, s16* out, int capacityFrames, int* outFreqIndex)
{
    if (!s_aacOpen)
        return -10;
    if (frame == NULL || length <= 0 || out == NULL || outFreqIndex == NULL)
        return -11;

    // Pre-filled with our buffers; read back after the call in case the library points elsewhere.
    s16* pcm[HEAACDEC_MAX_CHANNEL_NUM];
    std::memcpy(pcm, s_aacPcm, sizeof(pcm));
    u16 bytes = 0, freqIndex = 0;
    s32 r = HEAACDECExecute(s_aacWork, (u8*)frame, (u16)length, pcm, &bytes, &freqIndex);
    if (r != HEAACDEC_RET_OK)
        return r;
    *outFreqIndex = freqIndex;
    return Interleave(pcm, bytes, out, capacityFrames);
}

int SdAudio_End(s16* out, int capacityFrames, int* outFreqIndex)
{
    if (!s_aacOpen)
        return -10;
    if (out == NULL || outFreqIndex == NULL)
        return -11;

    s16* pcm[HEAACDEC_MAX_CHANNEL_NUM];
    std::memcpy(pcm, s_aacPcm, sizeof(pcm));
    u16 bytes = 0, freqIndex = 0;
    s32 r = HEAACDECEnd(s_aacWork, pcm, &bytes, &freqIndex);
    if (r != HEAACDEC_RET_OK)
        return r;
    *outFreqIndex = freqIndex;
    return Interleave(pcm, bytes, out, capacityFrames);
}

int SdAudio_LastPcmBytes()
{
    return s_aacLastBytes;
}

void SdAudio_Close()
{
    if (!s_aacOpen)
        return;
    HEAACDECClose(s_aacWork);
    s_aacOpen = 0;
}

}
