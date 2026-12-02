using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WiiUUnityTools;

/// <summary>One of a thread's measured parts, in depth-first order.</summary>
internal readonly record struct ProfilerSample(string Name, uint Microseconds, uint Start, int Children);

internal sealed record ProfilerThread(string Name, string Group, ProfilerSample[] Samples);

/// <summary>A profiler frame of a Wii U player of Unity 4.0.2 (2017.1.3), which is big-endian.</summary>
internal sealed class ProfilerFrame
{
    private const uint Version = 0x20170130, Trailer = 0xAFAFAFAF;
    // The sizes of what is in the arrays after the numbers; 1 is text.
    private static readonly int[] Arrays = [64, 44, 1, 52, 1, 12, 1, 4];

    private ProfilerFrame(uint[] head, uint[] memory, uint[] draw, uint[] other, ProfilerThread[] threads) =>
        (Head, Memory, Draw, Other, Threads) = (head, memory, draw, other, threads);

    private uint[] Head { get; }
    private uint[] Memory { get; }
    private uint[] Draw { get; }
    private uint[] Other { get; }
    public IReadOnlyList<ProfilerThread> Threads { get; }

    public double StartSeconds => Head[2] / 1e6;
    public double Milliseconds => Head[3] / 1000.0;
    public double UsedMb => Memory[0] / 1024.0;
    public double SystemMb => Memory[14] / 1024.0;
    public uint SetPassCalls => Draw[0];

    /// <summary>The numbers whose meaning is known, as the Editor names them.</summary>
    public IEnumerable<(string Name, double Value)> Values =>
    [
        ("Used Total (MB)", UsedMb), ("Used Unity (MB)", Memory[1] / 1024.0), ("Used Mono (MB)", Memory[2] / 1024.0), ("Used GfxDriver (MB)", Memory[3] / 1024.0),
        ("Used FMOD (MB)", Memory[4] / 1024.0), ("Used Profiler (MB)", Memory[6] / 1024.0), ("Reserved Total (MB)", Memory[7] / 1024.0), ("Total System Memory (MB)", SystemMb),
        ("Textures", Memory[15]), ("Textures (MB)", Memory[16] / 1024.0), ("Meshes", Memory[17]), ("Meshes (MB)", Memory[18] / 1024.0), ("Materials", Memory[19]),
        ("AnimationClips", Memory[21]), ("AnimationClips (MB)", Memory[22] / 1024.0), ("AudioClips", Memory[23]), ("AudioClips (MB)", Memory[24] / 1024.0),
        ("GameObjects in Scene", Memory[27]), ("Objects", Memory[28]), ("GC allocations in a frame", Memory[31]),
        ("SetPass Calls", Draw[0]), ("RenderTextures", Draw[21]), ("RenderTextures (MB)", Draw[22] / 1024.0), ("Vertex buffers", Draw[27]), ("Vertex buffers (MB)", Draw[28] / 1024.0),
        ("Playing Audio Sources", Other[87]), ("Audio CPU (%)", Other[108] / 10.0), ("Audio Memory (MB)", Other[112] / 1048576.0),
    ];

    /// <exception cref="InvalidDataException">It's not a whole frame of this version.</exception>
    public static ProfilerFrame Parse(ReadOnlySpan<byte> data)
    {
        var r = new Reader(data);
        r.Word();
        if (r.Word() is var version && version != Version) throw new InvalidDataException($"unknown version {version:X8}");
        var head = r.Words(5);
        var memory = r.Words(33);
        r.Word();
        while (r.Word() != 0xFFFFFFFF) r.Word();     // objects of each class
        r.Words(16);
        var draw = r.Words(51);
        var other = r.Words(15 + 29 + 19 + 20 + 3 + 45 + 13 + 18 + 18);
        foreach (var size in Arrays) r.Array(size);
        var threads = new ProfilerThread[r.Count(16)];
        for (var t = 0; t < threads.Length; t++)
        {
            var (name, group) = (r.Text(), r.Text());
            var numbers = new (uint Time, uint Start, uint Children)[r.Count(12)];
            for (var i = 0; i < numbers.Length; i++)
            {
                numbers[i] = (r.Word(), r.Word(), r.Word());
                if (numbers[i].Children >= numbers.Length - i) throw new InvalidDataException($"sample {i} of thread {t} has more parts than there are");
            }
            r.Array(12);
            r.Array(8);
            var samples = new ProfilerSample[numbers.Length];
            for (var i = 0; i < samples.Length; i++)
            {
                var sample = "(frame)";
                // A sample's name comes after a 1 the first time; then its group in the high half of a word. The
                // groups are a few dozen. The Editor crashes on a known name that comes with another group.
                var named = r.Word();
                if (named > 1) throw new InvalidDataException($"a sample of thread {t} is marked {named:X8}");
                if (named == 1)
                {
                    sample = r.Text();
                    var sampleGroup = r.Word();
                    if (sampleGroup >= 0x100 << 16) throw new InvalidDataException($"{sample} in group {sampleGroup:X8}");
                }
                samples[i] = new ProfilerSample(sample, numbers[i].Time, numbers[i].Start, (int)Math.Min(numbers[i].Children, int.MaxValue));
            }
            r.Array(4);
            r.Array(8);
            r.Array(1);
            threads[t] = new ProfilerThread(name, group, samples);
        }
        if (r.Word() != Trailer) throw new InvalidDataException("no end");
        if (!r.AtEnd) throw new InvalidDataException("more after the end");
        return new ProfilerFrame(head, memory, draw, other, threads);
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private int at;

        public readonly bool AtEnd => at == data.Length;

        private ReadOnlySpan<byte> Take(long bytes)
        {
            if (bytes > data.Length - at) throw new InvalidDataException($"ends early, at byte {at}");
            var part = data.Slice(at, (int)bytes);
            at += (int)bytes;
            return part;
        }

        public uint Word() => BinaryPrimitives.ReadUInt32BigEndian(Take(4));

        public uint[] Words(int count)
        {
            var words = new uint[count];
            for (var i = 0; i < count; i++) words[i] = Word();
            return words;
        }

        /// <summary>How many things of at least this size follow.</summary>
        public int Count(int size)
        {
            var count = Word();
            if ((long)count * size > data.Length - at) throw new InvalidDataException($"{count} of something at byte {at - 4}");
            return (int)count;
        }

        public void Array(int size) => Take(((long)Word() * size + 3) / 4 * 4);

        public string Text()
        {
            var length = data[at..].IndexOf((byte)0);
            if (length < 0) throw new InvalidDataException($"a text without an end at byte {at}");
            return Encoding.Latin1.GetString(Take((length / 4 + 1) * 4)[..length]);
        }
    }
}
