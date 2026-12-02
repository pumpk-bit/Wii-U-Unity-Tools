using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WiiUUnityTools;

/// <summary>What a recording has in it, as text.</summary>
internal static class ProfilerReport
{
    private sealed class Part { public double Inclusive, Self; public long Calls; }

    /// <param name="progress">How much of the file was read, 0 to 1.</param>
    public static string Make(string recording, IProgress<double>? progress, CancellationToken cancel)
    {
        var times = new List<double>();
        var worst = new List<(double Time, int Frame, double At, string Parts)>();
        var threads = new Dictionary<string, Dictionary<string, Part>>();
        var values = new Dictionary<string, (double Min, double Sum, double Max)>();
        var logs = new Dictionary<string, (int Frame, int Count, string Line)>();
        var bad = 0;
        double? first = null;
        double last = 0;
        string? stopped = null;
        using (var file = new FileStream(recording, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
        {
            try
            {
                foreach (var (id, payload, at) in ProfilerMessage.Read(file))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (ProfilerMessage.IsLog(id))
                    {
                        var line = ProfilerMessage.LogText(payload).Split('\n')[0].Trim();
                        if (line.Length > 200) line = line[..200] + "…";
                        // The same line with other numbers.
                        var key = new string(line.Where(c => !char.IsAsciiDigit(c)).ToArray());
                        logs[key] = logs.TryGetValue(key, out var seen) ? seen with { Count = seen.Count + 1 } : (times.Count, 1, line);
                        continue;
                    }
                    if (!id.AsSpan().SequenceEqual(ProfilerMessage.Frame)) continue;
                    ProfilerFrame frame;
                    try { frame = ProfilerFrame.Parse(payload); }
                    catch (InvalidDataException) { bad++; continue; }
                    first ??= frame.StartSeconds;
                    last = Math.Max(last, frame.StartSeconds);
                    times.Add(frame.Milliseconds);
                    foreach (var (name, value) in frame.Values)
                        values[name] = values.TryGetValue(name, out var v) ? (Math.Min(v.Min, value), v.Sum + value, Math.Max(v.Max, value)) : (value, value, value);
                    foreach (var thread in frame.Threads)
                    {
                        var name = thread.Group == "" ? thread.Name : $"{thread.Group}/{thread.Name}";
                        if (!threads.TryGetValue(name, out var parts)) threads[name] = parts = [];
                        Add(parts, thread.Samples);
                    }
                    if (worst.Count < 20 || frame.Milliseconds > worst[^1].Time)
                    {
                        var samples = frame.Threads.Count > 0 ? Selfs(frame.Threads[0].Samples) : [];
                        worst.Add((frame.Milliseconds, times.Count, frame.StartSeconds - first.Value, string.Join("; ", samples.GroupBy(s => s.Name)
                            .Select(g => (g.Key, Sum: g.Sum(s => s.Self))).OrderByDescending(g => g.Sum).Take(5).Select(g => $"{g.Key} {Show(g.Sum / 1000)}"))));
                        worst.Sort((a, b) => b.Time.CompareTo(a.Time));
                        if (worst.Count > 20) worst.RemoveAt(20);
                    }
                    if (times.Count % 50 == 0) progress?.Report(at / (double)Math.Max(1, file.Length));
                }
            }
            catch (InvalidDataException e) { stopped = e.Message; }
        }

        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{recording}").AppendLine();
        if (stopped is not null) text.AppendLine(CultureInfo.InvariantCulture, $"Only read up to a damaged place: {stopped}").AppendLine();
        if (bad > 0) text.AppendLine(CultureInfo.InvariantCulture, $"{bad} frames couldn't be read and are left out.").AppendLine();
        if (times.Count == 0)
        {
            text.AppendLine("There are no profiler frames in it.");
        }
        else
        {
            var sorted = times.Order().ToArray();
            double At(double part) => sorted[(int)Math.Min(sorted.Length - 1, part * sorted.Length)];
            text.AppendLine("The profiler itself makes the frames longer: use the shares, not the milliseconds. Draw calls and triangles are left out, as the Wii U counts too few.").AppendLine();
            text.AppendLine("FRAMES");
            text.AppendLine(CultureInfo.InvariantCulture, $"  {times.Count} frames over {last - first!.Value:0.0} s. Frames that Wi-Fi couldn't carry aren't in it.");
            text.AppendLine(CultureInfo.InvariantCulture, $"  Average {times.Average():0.0} ms, middle {At(0.5):0.0}, 90% under {At(0.9):0.0}, 99% under {At(0.99):0.0}, longest {sorted[^1]:0.0}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  Over 17.5 ms: {100.0 * times.Count(t => t > 17.5) / times.Count:0.0}%, over 34 ms: {100.0 * times.Count(t => t > 34) / times.Count:0.0}%").AppendLine();

            text.AppendLine("LONGEST FRAMES (the main thread's biggest parts by themselves, ms)");
            foreach (var (time, number, at, parts) in worst) text.AppendLine(CultureInfo.InvariantCulture, $"  {time,7:0.0} ms  frame {number,6}  {at,7:0.0} s  {parts}");
            text.AppendLine();

            foreach (var (name, parts) in threads)
            {
                // Most threads only wait.
                var biggest = parts.Where(p => p.Value.Self / times.Count >= 10).OrderByDescending(p => p.Value.Self).Take(40).ToArray();
                if (biggest.Length == 0) continue;
                text.AppendLine(CultureInfo.InvariantCulture, $"THREAD {name}, per frame");
                text.AppendLine("  with parts      itself   calls");
                foreach (var (part, p) in biggest)
                    text.AppendLine(CultureInfo.InvariantCulture, $"  {p.Inclusive / times.Count / 1000,7:0.00} ms  {p.Self / times.Count / 1000,7:0.00} ms  {(double)p.Calls / times.Count,6:0.0}  {part}");
                text.AppendLine();
            }

            text.AppendLine("MEMORY, RENDERING AND SOUND          least     average        most");
            foreach (var (name, v) in values.Where(v => v.Value.Max > 0)) text.AppendLine(CultureInfo.InvariantCulture, $"  {name,-28} {v.Min,11:0.0} {v.Sum / times.Count,11:0.0} {v.Max,11:0.0}");
            text.AppendLine();
        }
        if (logs.Count > 0)
        {
            text.AppendLine("LOG LINES (how often, and the frame before the first)");
            foreach (var (frame, count, line) in logs.Values) text.AppendLine(CultureInfo.InvariantCulture, $"  {count,6}×  frame {frame,6}  {line}");
        }
        return text.ToString();
    }

    private static string Show(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

    private static void Add(Dictionary<string, Part> parts, ProfilerSample[] samples)
    {
        foreach (var (name, time, self) in Selfs(samples))
        {
            if (!parts.TryGetValue(name, out var part)) parts[name] = part = new Part();
            part.Inclusive += time;
            part.Self += self;
            part.Calls++;
        }
    }

    /// <summary>Each sample's time with and without its children, in microseconds.</summary>
    internal static (string Name, double Time, double Self)[] Selfs(ProfilerSample[] samples)
    {
        var all = new (string Name, double Time, double Self)[samples.Length];
        var open = new Stack<(int Index, int Left)>();
        for (var i = 0; i < samples.Length; i++)
        {
            all[i] = (samples[i].Name, samples[i].Microseconds, samples[i].Microseconds);
            while (open.Count > 0 && open.Peek().Left == 0) open.Pop();
            if (open.Count > 0)
            {
                var (parent, left) = open.Pop();
                all[parent].Self -= samples[i].Microseconds;
                open.Push((parent, left - 1));
            }
            open.Push((i, samples[i].Children));
        }
        return all;
    }
}
