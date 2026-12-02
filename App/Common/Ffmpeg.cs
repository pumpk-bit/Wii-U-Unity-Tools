using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>Runs ffmpeg, which reads and converts all sounds and pictures.</summary>
internal static class Ffmpeg
{
    /// <param name="what">What the file should have, for the message when it hasn't: "sound" or "picture".</param>
    /// <exception cref="InvalidDataException">It didn't work; the message is for the user.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static void Run(string what, CancellationToken cancel, params string[] arguments)
    {
        Run("ffmpeg", what, cancel, false, ["-v", "error", "-nostdin", "-y", .. arguments]);
    }

    /// <summary>What ffprobe says about a file.</summary>
    public static string Probe(CancellationToken cancel, params string[] arguments) => Run("ffprobe", "video", cancel, true, ["-v", "error", .. arguments]);

    private static string Run(string name, string what, CancellationToken cancel, bool read, string[] arguments)
    {
        cancel.ThrowIfCancellationRequested();
        var tool = AppPaths.Ffmpeg(name)
            ?? throw new InvalidDataException(AppPaths.Now.FfmpegFolder is { Length: > 0 } chosen ? $"{name}.exe isn't in {chosen}. Choose ffmpeg's folder again on the Settings page."
                : $"{name} wasn't found. Install ffmpeg (winget install Gyan.FFmpeg) and start this app again, or choose its folder on the Settings page.");
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = read };
        if (read) start.StandardOutputEncoding = System.Text.Encoding.UTF8;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception e) { throw new InvalidDataException($"{name} can't be started: {e.Message}", e); }
        string errors, said = "";
        using (ProcessRunner.KillOnCancel(process, cancel))
        {
            var reading = read ? process.StandardOutput.ReadToEndAsync(CancellationToken.None) : Task.FromResult("");
            errors = process.StandardError.ReadToEnd();
            said = reading.GetAwaiter().GetResult();
            process.WaitForExit();
        }
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode == 0) return said;
        if (errors.Contains("matches no streams", StringComparison.Ordinal) || errors.Contains("received no packets", StringComparison.Ordinal)) throw new InvalidDataException($"There is no {what} in this file.");
        var reason = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? $"ffmpeg failed ({process.ExitCode})";
        // Without the "[out#0 @ 0000...]" in front.
        throw new InvalidDataException($"ffmpeg can't read this file.\n\n{Regex.Replace(reason, @"^(\[[^\]]*\]\s*)+", "")}");
    }
}
