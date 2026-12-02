namespace WiiUUnityTools;

/// <summary>Work that runs off the UI thread, so that what it uses is disposed only once it's done.</summary>
internal sealed class BackgroundWork
{
    private readonly HashSet<Task> running = [];

    public async Task<T> Run<T>(Func<T> job)
    {
        var task = Task.Run(job);
        running.Add(task);
        try { return await task; }
        finally { running.Remove(task); }
    }

    /// <summary>Does it now, or once the jobs that are still running are done.</summary>
    public void WhenIdle(Action then)
    {
        var last = running.ToArray();
        if (last.Length == 0) then();
        else _ = Task.WhenAll(last).ContinueWith(_ => then(), TaskScheduler.Default);
    }
}
