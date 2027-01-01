using JobTracker.Api.Data;

namespace JobTracker.Api.Search;

/// <summary>
/// Reads the posting behind each tracked job's link, once, so the tracker can show how well the job matches the
/// resume. Looks every minute for jobs added meanwhile, also by the user's AI app; a posting's text is then kept, as
/// postings disappear when the job is closed.
/// </summary>
public sealed class PostingFiller(IServiceScopeFactory scopes, IPostingReader reader, ILogger<PostingFiller> log, bool runOnTimer) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    // Leaves the first moments after starting to the page.
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(10);

    /// <summary>Between two links, as several can be to the same site; the tests don't wait.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Whether links are read at all (off in the tests and for the "mcp" command).</summary>
    public bool Runs => runOnTimer;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!runOnTimer) return;
        try
        {
            await Task.Delay(StartDelay, stoppingToken);
            using var timer = new PeriodicTimer(Tick);
            do
            {
                try { await ReadMissingAsync(stoppingToken); }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogError(e, "Reading the postings of tracked jobs failed");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task ReadMissingAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = await JobPostings.ToReadAsync(db, ct);
        var found = 0;
        foreach (var (id, role, url) in jobs)
        {
            var text = await reader.ReadAsync(url, role, ct);
            if (JobPostings.Clean(text) is not null) found++;
            await JobPostings.ReadAsync(db, id, url, text, ct);
            await Task.Delay(Pause, ct);
        }
        if (jobs.Count > 0) log.LogInformation("Read the postings of tracked jobs: {Found} of {Count} links gave one", found, jobs.Count);
    }
}
