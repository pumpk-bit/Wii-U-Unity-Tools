using System.ComponentModel;
using System.Diagnostics;

namespace WiiUUnityTools;

/// <summary>Runs the console programs the app uses (makecfmaster, cdecrypt, cnuspacker, ffmpeg) without a window.</summary>
internal static class ProcessRunner
{
    /// <summary>Runs a program to its end, giving each line it prints (null at the end of each stream). Its exit code.</summary>
    /// <exception cref="InvalidOperationException">It can't be started.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; the program is killed.</exception>
    public static int Run(ProcessStartInfo start, Action<string?> line, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => line(e.Data);
        process.ErrorDataReceived += (_, e) => line(e.Data);
        try { process.Start(); }
        catch (Win32Exception e) { throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(start.FileName)} can't be started: {e.Message}"); }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (KillOnCancel(process, cancel)) process.WaitForExit();
        cancel.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    /// <summary>Kills the program and what it started when the token is cancelled; dispose it once the program has ended.</summary>
    public static CancellationTokenRegistration KillOnCancel(Process process, CancellationToken cancel) => cancel.Register(() =>
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
    });
}
