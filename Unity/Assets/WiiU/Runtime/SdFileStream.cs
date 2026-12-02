using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// A read-only file on the SD card read through SdCardPlugin (SdFile_*) instead of Mono's FileStream: Mono's read
// crashes the game (a segfault in MonoIO.Read) when the card is taken out mid-read, while the plugin returns the error
// (an IOException here). Used for files read while the game runs: WavLoader, WavStream and Mp4Demuxer (videos, .m4a).
// Elsewhere (the editor) it's a FileStream.
#pragma warning disable 0169, 0414, 0649 // fields only used in the Wii U build
public sealed class SdFileStream : Stream
{
    public static Stream OpenRead(string path)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        return new SdFileStream(path);
#else
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
#endif
    }

#if UNITY_WIIU && !UNITY_EDITOR
    [DllImport("SdCardPlugin")] static extern IntPtr SdFile_Open(byte[] path, out uint size, out int status);
    [DllImport("SdCardPlugin")] static extern int SdFile_Read(IntPtr file, IntPtr dst, uint bytes, uint pos);
    [DllImport("SdCardPlugin")] static extern void SdFile_Close(IntPtr file);
#endif

    // Whole small files (settings, text, pictures) without File.ReadAll*, which read through Mono too.
    // IOException when the card is taken out mid-read.
    public static byte[] ReadAllBytes(string path)
    {
        using (Stream s = OpenRead(path))
        {
            long size = s.Length;
            if (size > int.MaxValue) throw new IOException(Path.GetFileName(path) + " is too big");
            byte[] data = new byte[size];
            int done = 0;
            while (done < data.Length)
            {
                int n = s.Read(data, done, data.Length - done);
                if (n <= 0) throw new EndOfStreamException(Path.GetFileName(path) + ": ended early");
                done += n;
            }
            return data;
        }
    }

    // As File.ReadAllText: UTF-8 unless a byte order mark says otherwise.
    public static string ReadAllText(string path)
    {
        using (StreamReader reader = new StreamReader(new MemoryStream(ReadAllBytes(path)), Encoding.UTF8, true))
            return reader.ReadToEnd();
    }

    const int CacheSize = 64 * 1024;   // small reads (box headers) come from here

    readonly string name;
    IntPtr file;
    readonly long length;
    long position;
    readonly byte[] cache = new byte[CacheSize];
    long cacheStart = -1;
    int cacheCount;

    SdFileStream(string path)
    {
        name = Path.GetFileName(path);
#if UNITY_WIIU && !UNITY_EDITOR
        uint size;
        int status;
        file = SdFile_Open(Encoding.UTF8.GetBytes(path + "\0"), out size, out status);
        if (file == IntPtr.Zero) throw new IOException(name + ": can't open it on the SD card (FSStatus " + status + ")");
        length = size;
#endif
    }

    public override bool CanRead { get { return file != IntPtr.Zero; } }
    public override bool CanSeek { get { return file != IntPtr.Zero; } }
    public override bool CanWrite { get { return false; } }
    public override long Length { get { return length; } }
    public override long Position
    {
        get { return position; }
        set { Seek(value, SeekOrigin.Begin); }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long to;
        switch (origin)
        {
            case SeekOrigin.Begin: to = offset; break;
            case SeekOrigin.Current: to = position + offset; break;
            default: to = length + offset; break;
        }
        // As FileStream: before the start is an error (the plugin takes the position unsigned).
        if (to < 0) throw new IOException(name + ": seek before the start of the file");
        position = to;
        return position;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (file == IntPtr.Zero) throw new ObjectDisposedException(name);
        if (count <= 0 || position >= length) return 0;
        if (position + count > length) count = (int)(length - position);

        // Big reads (a video frame) go straight into the caller's buffer.
        if (count >= CacheSize)
        {
            int n = Native(buffer, offset, count, position);
            position += n;
            return n;
        }
        if (cacheStart < 0 || position < cacheStart || position + count > cacheStart + cacheCount)
        {
            cacheStart = -1;
            int want = (int)Math.Min(CacheSize, length - position);
            cacheCount = Native(cache, 0, want, position);
            cacheStart = position;
        }
        int at = (int)(position - cacheStart);
        int got = Math.Min(count, cacheCount - at);
        if (got <= 0) return 0;
        Buffer.BlockCopy(cache, at, buffer, offset, got);
        position += got;
        return got;
    }

    int Native(byte[] buffer, int offset, int count, long pos)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        int r;
        try
        {
            r = SdFile_Read(file, new IntPtr(pin.AddrOfPinnedObject().ToInt64() + offset), (uint)count, (uint)pos);
        }
        finally
        {
            pin.Free();
        }
        if (r < 0) throw new IOException(name + ": SD card read failed (FSStatus " + r + "; the card was taken out?)");
        return r;
#else
        return 0;
#endif
    }

    protected override void Dispose(bool disposing)
    {
#if UNITY_WIIU && !UNITY_EDITOR
        if (file != IntPtr.Zero) SdFile_Close(file);
#endif
        file = IntPtr.Zero;
        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override void SetLength(long value) { throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
}
