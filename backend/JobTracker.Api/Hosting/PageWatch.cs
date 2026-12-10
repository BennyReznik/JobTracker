namespace JobTracker.Api.Hosting;

/// <summary>
/// Stops the downloaded program when the user closes Job Tracker in the browser.
/// Each open page keeps a connection to /api/presence. When the last one closes and none comes back
/// within <see cref="Grace"/> (a page reload or a brief network hiccup), the app stops.
/// Nothing happens until a page has connected at least once, so starting without a browser keeps it running.
/// </summary>
public sealed class PageWatch(bool enabled, TimeSpan grace, Action stop, ILogger<PageWatch> log)
{
    private readonly Lock _lock = new();
    private int _open;
    private long _generation;
    private bool _anyOpened;

    public bool Enabled => enabled;
    public TimeSpan Grace => grace;
    public int OpenPages { get { lock (_lock) return _open; } }

    /// <summary>Whether a page has opened since the program started.</summary>
    public bool AnyOpened { get { lock (_lock) return _anyOpened; } }

    /// <summary>A page opened. Dispose the result when it closes.</summary>
    public IDisposable PageOpened()
    {
        lock (_lock)
        {
            _anyOpened = true;
            _open++;
            _generation++;   // cancels a pending stop
        }
        return new Closer(this);
    }

    private void PageClosed()
    {
        long generation;
        lock (_lock)
        {
            _open--;
            if (_open > 0 || !enabled) return;
            generation = ++_generation;
        }
        _ = StopLaterAsync(generation);
    }

    private async Task StopLaterAsync(long generation)
    {
        await Task.Delay(grace);
        lock (_lock)
        {
            if (_open > 0 || _generation != generation) return;   // a page came back
        }
        log.LogInformation("The Job Tracker page was closed, so Job Tracker is stopping");
        stop();
    }

    private sealed class Closer(PageWatch watch) : IDisposable
    {
        private int _closed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) watch.PageClosed();
        }
    }
}
