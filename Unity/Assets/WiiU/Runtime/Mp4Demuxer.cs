using System;
using System.Collections.Generic;
using System.IO;

// Reads the sample tables of a non-fragmented MP4 (moov anywhere in the file) and hands out
// samples. Video samples can be converted from MP4's length-prefixed NAL units to the
// start-code byte stream the Wii U H.264 decoder expects, with SPS/PPS before each keyframe.
// MP4 is big-endian; everything is read byte-wise so it works on both PC and Wii U.
public sealed class Mp4Demuxer : IDisposable
{
    public sealed class Track
    {
        public int Id;
        public string Handler;      // "vide" / "soun"
        public string Codec;        // "avc1" / "mp4a" / ...
        public int Timescale;
        public long Duration;
        public int Width, Height;               // video
        public int Channels, SampleRate;        // audio
        public int AacObjectType, AacFreqIndex, AacChannels;   // from the esds AudioSpecificConfig (2 = AAC-LC, 5 = HE-AAC)
        public long MediaStart;                 // edit list start in Timescale units (encoder delay / B-frame offset)
        public int AvcProfile, AvcLevel, NalLengthSize;
        public List<byte[]> Sps = new List<byte[]>();
        public List<byte[]> Pps = new List<byte[]>();

        public long[] Offsets;
        public int[] Sizes;
        public long[] Dts;          // decode timestamps, in Timescale units
        public long[] Pts;          // presentation timestamps
        public bool[] Keyframe;
        public int MaxSampleSize;

        public int SampleCount { get { return Sizes != null ? Sizes.Length : 0; } }
        public double DurationSeconds { get { return Timescale > 0 ? (double)Duration / Timescale : 0; } }
        public double PtsSeconds(int i) { return (double)Pts[i] / Timescale; }
        // Presentation time on the movie timeline, after the edit list offset.
        public double TimeSeconds(int i) { return (double)(Pts[i] - MediaStart) / Timescale; }
    }

    public readonly List<Track> Tracks = new List<Track>();
    private readonly Stream file;   // SdFileStream: Mono's FileStream crashes when the SD card is taken out mid-read

    public Mp4Demuxer(string path)
    {
        file = SdFileStream.OpenRead(path);
        try
        {
            ParseTopLevel();
        }
        catch
        {
            file.Dispose();   // nobody gets a demuxer to dispose: close the file here
            throw;
        }
    }

    public void Dispose()
    {
        file.Dispose();
    }

    public Track FindTrack(string handler)
    {
        foreach (Track t in Tracks)
            if (t.Handler == handler)
                return t;
        return null;
    }

    // Thread-safe: the video and audio decode threads share the file.
    public byte[] ReadSample(Track t, int index)
    {
        byte[] data = new byte[t.Sizes[index]];
        ReadSample(t, index, ref data);
        return data;
    }

    // The same into `buffer` (replaced by a bigger one if too small), so a decode loop allocates nothing per sample.
    // Returns the sample's size; the bytes after it in the buffer are left as they were.
    public int ReadSample(Track t, int index, ref byte[] buffer)
    {
        int size = t.Sizes[index];
        if (buffer == null || buffer.Length < size)
            buffer = new byte[Math.Max(size, t.MaxSampleSize)];
        lock (file)
        {
            file.Seek(t.Offsets[index], SeekOrigin.Begin);
            ReadFully(buffer, 0, size);
        }
        return size;
    }

    readonly object annexLock = new object();
    byte[] annexSample;   // under annexLock: the sample being converted

    // Converts sample `index` to Annex B into `output` (resized if too small). Returns the byte count.
    public int ReadVideoSampleAnnexB(Track t, int index, ref byte[] output)
    {
        lock (annexLock)
            return ToAnnexB(t, index, ref output);
    }

    int ToAnnexB(Track t, int index, ref byte[] output)
    {
        int sampleLength = ReadSample(t, index, ref annexSample);
        byte[] sample = annexSample;
        int extra = 0;
        if (t.Keyframe[index])
        {
            foreach (byte[] s in t.Sps) extra += 4 + s.Length;
            foreach (byte[] p in t.Pps) extra += 4 + p.Length;
        }
        // Start codes replace the length fields one for one when NalLengthSize is 4; allow for smaller fields.
        int needed = extra + sampleLength * 2 + 16;
        if (output == null || output.Length < needed)
            output = new byte[needed];

        int o = 0;
        if (t.Keyframe[index])
        {
            foreach (byte[] s in t.Sps) o = WriteNal(output, o, s, 0, s.Length);
            foreach (byte[] p in t.Pps) o = WriteNal(output, o, p, 0, p.Length);
        }

        int pos = 0, n = t.NalLengthSize;
        while (pos + n <= sampleLength)
        {
            int len = 0;
            for (int k = 0; k < n; k++)
                len = (len << 8) | sample[pos + k];
            pos += n;
            if (len <= 0 || pos + len > sampleLength)
                break;
            o = WriteNal(output, o, sample, pos, len);
            pos += len;
        }
        return o;
    }

    static int WriteNal(byte[] dst, int o, byte[] src, int start, int len)
    {
        dst[o] = 0; dst[o + 1] = 0; dst[o + 2] = 0; dst[o + 3] = 1;
        Buffer.BlockCopy(src, start, dst, o + 4, len);
        return o + 4 + len;
    }

    void ReadFully(byte[] buf, int offset, int count)
    {
        while (count > 0)
        {
            int r = file.Read(buf, offset, count);
            if (r <= 0)
                throw new EndOfStreamException("Unexpected end of MP4 file");
            offset += r;
            count -= r;
        }
    }

    // ---- box parsing ----

    void ParseTopLevel()
    {
        long pos = 0, end = file.Length;
        byte[] head = new byte[16];
        while (pos + 8 <= end)
        {
            file.Seek(pos, SeekOrigin.Begin);
            ReadFully(head, 0, 8);
            long size = U32(head, 0);
            string type = FourCC(head, 4);
            int headerSize = 8;
            if (size == 1)
            {
                ReadFully(head, 8, 8);
                size = (long)U64(head, 8);
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - pos;
            }
            if (size < headerSize)
                break;

            if (type == "moov")
            {
                byte[] moov = new byte[size - headerSize];
                ReadFully(moov, 0, moov.Length);
                ParseMoov(moov);
                return;
            }
            pos += size;
        }
        throw new FormatException("No moov box found");
    }

    void ParseMoov(byte[] d)
    {
        foreach (Box b in Children(d, 0, d.Length))
            if (b.Type == "trak")
            {
                Track t = new Track();
                ParseTrak(d, b, t);
                if (t.Sizes != null)
                    Tracks.Add(t);
            }
    }

    void ParseTrak(byte[] d, Box trak, Track t)
    {
        foreach (Box b in Children(d, trak.Body, trak.End))
        {
            if (b.Type == "tkhd")
            {
                int v = d[b.Body];
                t.Id = (int)U32(d, b.Body + (v == 1 ? 20 : 12));
            }
            else if (b.Type == "edts")
            {
                Box elst = Find(d, b.Body, b.End, "elst");
                if (elst != null)
                    ParseElst(d, elst, t);
            }
            else if (b.Type == "mdia")
            {
                foreach (Box m in Children(d, b.Body, b.End))
                {
                    if (m.Type == "mdhd")
                    {
                        int v = d[m.Body];
                        t.Timescale = (int)U32(d, m.Body + (v == 1 ? 20 : 12));
                        t.Duration = v == 1 ? (long)U64(d, m.Body + 24) : U32(d, m.Body + 16);
                    }
                    else if (m.Type == "hdlr")
                    {
                        t.Handler = FourCC(d, m.Body + 8);
                    }
                    else if (m.Type == "minf")
                    {
                        Box stbl = Find(d, m.Body, m.End, "stbl");
                        if (stbl != null)
                            ParseStbl(d, stbl, t);
                    }
                }
            }
        }
    }

    void ParseStbl(byte[] d, Box stbl, Track t)
    {
        long[] chunkOffsets = null;
        int[] stscFirst = null, stscCount = null;
        int[] sizes = null;
        int fixedSize = 0, sampleCount = 0;
        List<int> sttsCount = new List<int>(), sttsDelta = new List<int>();
        List<int> cttsCount = null, cttsOffset = null;
        List<int> syncSamples = null;

        foreach (Box b in Children(d, stbl.Body, stbl.End))
        {
            int p = b.Body + 4; // skip version/flags
            switch (b.Type)
            {
                case "stsd":
                    ParseStsd(d, b, t);
                    break;
                case "stts":
                {
                    int n = (int)U32(d, p); p += 4;
                    for (int i = 0; i < n; i++, p += 8)
                    {
                        sttsCount.Add((int)U32(d, p));
                        sttsDelta.Add((int)U32(d, p + 4));
                    }
                    break;
                }
                case "ctts":
                {
                    cttsCount = new List<int>(); cttsOffset = new List<int>();
                    int n = (int)U32(d, p); p += 4;
                    for (int i = 0; i < n; i++, p += 8)
                    {
                        cttsCount.Add((int)U32(d, p));
                        cttsOffset.Add((int)U32(d, p + 4)); // signed in version 1; unsigned values fit too
                    }
                    break;
                }
                case "stss":
                {
                    syncSamples = new List<int>();
                    int n = (int)U32(d, p); p += 4;
                    for (int i = 0; i < n; i++, p += 4)
                        syncSamples.Add((int)U32(d, p));
                    break;
                }
                case "stsz":
                {
                    fixedSize = (int)U32(d, p);
                    sampleCount = (int)U32(d, p + 4);
                    p += 8;
                    if (fixedSize == 0)
                    {
                        sizes = new int[sampleCount];
                        for (int i = 0; i < sampleCount; i++, p += 4)
                            sizes[i] = (int)U32(d, p);
                    }
                    break;
                }
                case "stsc":
                {
                    int n = (int)U32(d, p); p += 4;
                    stscFirst = new int[n]; stscCount = new int[n];
                    for (int i = 0; i < n; i++, p += 12)
                    {
                        stscFirst[i] = (int)U32(d, p);
                        stscCount[i] = (int)U32(d, p + 4);
                    }
                    break;
                }
                case "stco":
                {
                    int n = (int)U32(d, p); p += 4;
                    chunkOffsets = new long[n];
                    for (int i = 0; i < n; i++, p += 4)
                        chunkOffsets[i] = U32(d, p);
                    break;
                }
                case "co64":
                {
                    int n = (int)U32(d, p); p += 4;
                    chunkOffsets = new long[n];
                    for (int i = 0; i < n; i++, p += 8)
                        chunkOffsets[i] = (long)U64(d, p);
                    break;
                }
            }
        }

        if (sampleCount == 0 || chunkOffsets == null || stscFirst == null)
            return;

        if (sizes == null)
        {
            sizes = new int[sampleCount];
            for (int i = 0; i < sampleCount; i++)
                sizes[i] = fixedSize;
        }

        // Sample offsets from chunk offsets + sample-to-chunk runs.
        long[] offsets = new long[sampleCount];
        int s = 0;
        for (int c = 0; c < chunkOffsets.Length && s < sampleCount; c++)
        {
            int run = 0;
            for (int r = stscFirst.Length - 1; r >= 0; r--)
                if (c + 1 >= stscFirst[r]) { run = stscCount[r]; break; }
            long off = chunkOffsets[c];
            for (int k = 0; k < run && s < sampleCount; k++, s++)
            {
                offsets[s] = off;
                off += sizes[s];
            }
        }

        long[] dts = new long[sampleCount];
        long tcur = 0;
        int idx = 0;
        for (int e = 0; e < sttsCount.Count; e++)
            for (int k = 0; k < sttsCount[e] && idx < sampleCount; k++, idx++)
            {
                dts[idx] = tcur;
                tcur += sttsDelta[e];
            }

        long[] pts = new long[sampleCount];
        Array.Copy(dts, pts, sampleCount);
        if (cttsCount != null)
        {
            idx = 0;
            for (int e = 0; e < cttsCount.Count; e++)
                for (int k = 0; k < cttsCount[e] && idx < sampleCount; k++, idx++)
                    pts[idx] = dts[idx] + cttsOffset[e];
        }

        bool[] key = new bool[sampleCount];
        if (syncSamples == null)
        {
            for (int i = 0; i < sampleCount; i++) key[i] = true;
        }
        else
        {
            foreach (int k in syncSamples)
                if (k >= 1 && k <= sampleCount) key[k - 1] = true;
        }

        int max = 0;
        foreach (int z in sizes) if (z > max) max = z;

        t.Offsets = offsets;
        t.Sizes = sizes;
        t.Dts = dts;
        t.Pts = pts;
        t.Keyframe = key;
        t.MaxSampleSize = max;
    }

    void ParseStsd(byte[] d, Box stsd, Track t)
    {
        int p = stsd.Body + 8; // version/flags + entry count
        if (p + 8 > stsd.End)
            return;
        int entrySize = (int)U32(d, p);
        t.Codec = FourCC(d, p + 4);
        int body = p + 8;
        int end = Math.Min(p + entrySize, stsd.End);

        if (t.Handler == "vide")
        {
            // VisualSampleEntry: 6 reserved + 2 dref + 16 predefined/reserved, then width/height
            t.Width = (int)U16(d, body + 24);
            t.Height = (int)U16(d, body + 26);
            Box avcC = Find(d, body + 78, end, "avcC");
            if (avcC != null)
            {
                int a = avcC.Body;
                t.AvcProfile = d[a + 1];
                t.AvcLevel = d[a + 3];
                t.NalLengthSize = (d[a + 4] & 3) + 1;
                int numSps = d[a + 5] & 0x1F;
                int q = a + 6;
                for (int i = 0; i < numSps; i++)
                {
                    int len = (int)U16(d, q);
                    t.Sps.Add(Slice(d, q + 2, len));
                    q += 2 + len;
                }
                int numPps = d[q++];
                for (int i = 0; i < numPps; i++)
                {
                    int len = (int)U16(d, q);
                    t.Pps.Add(Slice(d, q + 2, len));
                    q += 2 + len;
                }
            }
        }
        else if (t.Handler == "soun")
        {
            // AudioSampleEntry: 6 reserved + 2 dref + 8 version/vendor, channels, sample size, 4 reserved, rate 16.16
            t.Channels = (int)U16(d, body + 16);
            t.SampleRate = (int)(U32(d, body + 24) >> 16);
            Box esds = Find(d, body + 28, end, "esds");
            if (esds != null)
                ParseEsds(d, esds, t);
        }
    }

    // Edit list: the first non-empty edit gives where presentation starts in the media
    // (AAC encoder delay, or the B-frame offset for video).
    static void ParseElst(byte[] d, Box elst, Track t)
    {
        int v = d[elst.Body];
        int n = (int)U32(d, elst.Body + 4);
        int p = elst.Body + 8;
        for (int i = 0; i < n; i++)
        {
            long mediaTime = v == 1 ? (long)U64(d, p + 8) : (int)U32(d, p + 4);
            p += v == 1 ? 20 : 12;
            if (mediaTime >= 0)
            {
                t.MediaStart = mediaTime;
                return;
            }
        }
    }

    // esds -> ES_Descriptor (3) -> DecoderConfigDescriptor (4) -> DecoderSpecificInfo (5) = AudioSpecificConfig
    static void ParseEsds(byte[] d, Box esds, Track t)
    {
        int p = esds.Body + 4, end = esds.End;
        while (p < end)
        {
            int tag = d[p++];
            int len = 0;
            for (int k = 0; k < 4 && p < end; k++)
            {
                int b = d[p++];
                len = (len << 7) | (b & 0x7F);
                if ((b & 0x80) == 0) break;
            }
            if (tag == 3)
            {
                int flags = d[p + 2];
                p += 3;
                if ((flags & 0x80) != 0) p += 2;            // streamDependenceFlag
                if ((flags & 0x40) != 0) p += 1 + d[p];     // URL_Flag
                if ((flags & 0x20) != 0) p += 2;            // OCRstreamFlag
            }
            else if (tag == 4)
            {
                p += 13;    // objectTypeIndication, streamType, bufferSize, maxBitrate, avgBitrate
            }
            else if (tag == 5)
            {
                // 5 bits object type, 4 bits frequency index, 4 bits channel configuration
                int cfg = (int)U16(d, p);
                t.AacObjectType = cfg >> 11;
                t.AacFreqIndex = (cfg >> 7) & 0xF;
                t.AacChannels = (cfg >> 3) & 0xF;
                return;
            }
            else
            {
                p += len;
            }
        }
    }

    // ---- helpers ----

    sealed class Box
    {
        public string Type;
        public int Body, End;
    }

    static IEnumerable<Box> Children(byte[] d, int start, int end)
    {
        int pos = start;
        while (pos + 8 <= end)
        {
            long size = U32(d, pos);
            string type = FourCC(d, pos + 4);
            int header = 8;
            if (size == 1) { size = (long)U64(d, pos + 8); header = 16; }
            else if (size == 0) size = end - pos;
            if (size < header || pos + size > end)
                yield break;
            yield return new Box { Type = type, Body = pos + header, End = (int)(pos + size) };
            pos += (int)size;
        }
    }

    static Box Find(byte[] d, int start, int end, string type)
    {
        foreach (Box b in Children(d, start, end))
            if (b.Type == type)
                return b;
        return null;
    }

    static byte[] Slice(byte[] d, int start, int len)
    {
        byte[] r = new byte[len];
        Buffer.BlockCopy(d, start, r, 0, len);
        return r;
    }

    static uint U16(byte[] d, int p) { return (uint)(d[p] << 8 | d[p + 1]); }
    static uint U32(byte[] d, int p) { return (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]); }
    static ulong U64(byte[] d, int p) { return (ulong)U32(d, p) << 32 | U32(d, p + 4); }
    static string FourCC(byte[] d, int p) { return new string(new[] { (char)d[p], (char)d[p + 1], (char)d[p + 2], (char)d[p + 3] }); }
}
