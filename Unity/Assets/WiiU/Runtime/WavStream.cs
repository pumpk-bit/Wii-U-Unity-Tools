using System;
using System.Threading;
using UnityEngine;

// A WAV played straight from its file (a song on the SD card), as a streaming AudioClip.
//
// A non-streamed clip of a whole song is Unity's float PCM in one native block: ~85 MB for 4 minutes of stereo, and
// with video buffers loaded the Wii U may have no block that big ("dlmalloc: out of memory" in FMODSample). Here
// only a 1 s ring of samples is in memory.
//
// A reader thread keeps the ring full from the file, so an SD card stall doesn't reach the audio callback. The clip
// stays on time: the callback always moves the play position on, and a frame the ring doesn't have yet plays as
// silence and is dropped (so after a stall the music doesn't fall behind the AudioSource's time). Seeks (a resume after
// pause sets timeSamples, a loop) refill the ring from the new position.
//
// Nothing is allocated while playing. The reader thread ends after IdleExitMs without reads (the clip is
// stopped or paused) and is started again by the callback.
public sealed class WavStream : IDisposable
{
    const int ChunkFrames = 4096;
    const float RingSeconds = 1f;
    const int PrefillChunks = 3;     // read at once on a seek (~0.25 s), the reader thread does the rest
    const int IdleExitMs = 2000;
    const int WaitMs = 100;

    public AudioClip Clip { get; private set; }

    // Callbacks that got less than they asked for (the SD card was too slow); for the logs.
    public int Underruns { get; private set; }

    readonly WavLoader.Wav wav;
    readonly int channels;
    readonly int ringFrames;
    readonly float[] ring;           // interleaved samples, ringFrames frames
    readonly byte[] bytes;           // one chunk of the file (reader side)
    readonly float[] chunk;          // the same, decoded
    readonly object ringLock = new object();
    readonly object fileLock = new object();

    // Under ringLock. The ring holds frames [ringFrame, readFrame) starting at ring index ringStart.
    long ringFrame, readFrame;
    int ringStart, ringCount;
    long playFrame;                  // the next frame the clip plays
    Thread reader;
    bool disposed;

    long fileFrame;                  // under fileLock: the frame the file stream is at

    public static WavStream Open(string path)
    {
        WavLoader.Wav wav = WavLoader.Open(path);
        try
        {
            return new WavStream(wav);
        }
        catch
        {
            wav.stream.Dispose();
            throw;
        }
    }

    WavStream(WavLoader.Wav wav)
    {
        if (wav.frames <= 0)
            throw new FormatException(wav.name + ": no audio data");
        this.wav = wav;
        channels = wav.channels;
        ringFrames = Math.Max(ChunkFrames * 2, (int)(wav.rate * RingSeconds));
        ring = new float[ringFrames * channels];
        bytes = new byte[ChunkFrames * wav.blockAlign];
        chunk = new float[ChunkFrames * channels];

        while (ReadChunk()) { }      // the first second, so the song starts without waiting for the reader
        Clip = AudioClip.Create(wav.name, wav.frames, channels, wav.rate, true, OnRead, OnSetPosition);
    }

    // Back to the start (a song started again with the clip still loaded).
    public void Rewind()
    {
        OnSetPosition(0);
    }

    // Main thread. Destroys the clip too.
    public void Dispose()
    {
        lock (ringLock)
        {
            if (disposed) return;
            disposed = true;
            Monitor.PulseAll(ringLock);
        }
        lock (fileLock) wav.stream.Dispose();
        if (Clip != null) UnityEngine.Object.Destroy(Clip);
        Clip = null;
    }

    // Unity's PCMReaderCallback (off the main thread on the Wii U, like SdVideoPlayer's).
    void OnRead(float[] data)
    {
        int frames = data.Length / channels;
        int got = 0;
        bool wantReader;
        lock (ringLock)
        {
            Drop(playFrame - ringFrame);   // frames the play position passed while the ring was empty
            if (ringFrame == playFrame)
            {
                got = Math.Min(frames, ringCount);
                int first = Math.Min(got, ringFrames - ringStart);
                Array.Copy(ring, ringStart * channels, data, 0, first * channels);
                if (got > first) Array.Copy(ring, 0, data, first * channels, (got - first) * channels);
                Drop(got);
            }
            playFrame += frames;
            Monitor.Pulse(ringLock);
            wantReader = reader == null && !disposed;
        }
        if (got < frames)
        {
            Array.Clear(data, got * channels, (frames - got) * channels);
            if (playFrame - frames < wav.frames) Underruns++;
        }
        if (wantReader) StartReader();
    }

    // Unity's PCMSetPositionCallback: Play, a loop, AudioSource.timeSamples.
    void OnSetPosition(int position)
    {
        lock (ringLock)
        {
            if (position >= ringFrame && position <= readFrame)
            {
                Drop(position - ringFrame);      // already in the ring (the start, right after loading)
                playFrame = position;
                return;
            }
            playFrame = ringFrame = readFrame = position;
            ringStart = ringCount = 0;
        }
        for (int i = 0; i < PrefillChunks && ReadChunk(); i++) { }
        StartReader();
    }

    // Under ringLock: frees the ring's first frames.
    void Drop(long frames)
    {
        if (frames <= 0) return;
        int n = (int)Math.Min(frames, ringCount);
        ringStart = (ringStart + n) % ringFrames;
        ringCount -= n;
        ringFrame += n;
    }

    void StartReader()
    {
        lock (ringLock)
        {
            if (reader != null || disposed) return;
            reader = new Thread(ReaderLoop);
            reader.IsBackground = true;
            reader.Name = "WavStream " + wav.name;
            reader.Start();
        }
    }

    void ReaderLoop()
    {
        int idleMs = 0;
        try
        {
            while (true)
            {
                if (ReadChunk()) { idleMs = 0; continue; }
                lock (ringLock)
                {
                    if (disposed) break;
                    // Pulsed by every callback: no pulse for IdleExitMs means nothing is playing.
                    if (Monitor.Wait(ringLock, WaitMs)) idleMs = 0;
                    else if ((idleMs += WaitMs) >= IdleExitMs) break;
                }
            }
        }
        catch (Exception e)
        {
            if (!disposed) Debug.LogError("WavStream: " + wav.name + ": " + e.Message);
        }
        finally
        {
            lock (ringLock) reader = null;
        }
    }

    // Reads the next chunk into the ring. False when the ring has no room for it or the file has ended.
    bool ReadChunk()
    {
        lock (fileLock)
        {
            long from;
            int space;
            lock (ringLock)
            {
                if (disposed) return false;
                // Behind the play position (the ring ran dry, so it is empty): go on from where the clip is.
                if (readFrame < playFrame)
                {
                    ringFrame = readFrame = playFrame;
                    ringStart = ringCount = 0;
                }
                from = readFrame;
                space = ringFrames - ringCount;
            }
            int frames = (int)Math.Min(ChunkFrames, wav.frames - from);
            if (frames <= 0 || space < frames) return false;

            if (fileFrame != from)
                wav.stream.Seek(wav.dataOffset + from * wav.blockAlign, System.IO.SeekOrigin.Begin);
            int size = frames * wav.blockAlign;
            int got = WavLoader.ReadFully(wav.stream, bytes, size);
            if (got < size) Array.Clear(bytes, got, size - got);   // a file cut short: silence
            fileFrame = from + frames;
            WavLoader.Decode(wav, bytes, frames, chunk);

            lock (ringLock)
            {
                if (readFrame != from) return true;   // a seek meanwhile: this chunk is from the old position
                int end = (ringStart + ringCount) % ringFrames;
                int first = Math.Min(frames, ringFrames - end);
                Array.Copy(chunk, 0, ring, end * channels, first * channels);
                if (frames > first) Array.Copy(chunk, first * channels, ring, 0, (frames - first) * channels);
                ringCount += frames;
                readFrame += frames;
            }
            return true;
        }
    }
}
