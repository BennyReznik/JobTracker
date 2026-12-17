using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Search;

/// <summary>What a check did.</summary>
public record CheckResult(int Companies, int NewJobs, int Failed);

/// <summary>
/// Reads the watched companies' job boards every few hours (SearchSettings.CheckEveryHours) and puts every job that isn't
/// tracked yet in the Found inbox, where the user filters them. Also checks when asked ("Check now", a company just
/// added). One check runs at a time, one company after the other; a company that fails doesn't stop the others.
/// </summary>
public sealed class JobWatcher(
    IServiceScopeFactory scopes, IJobBoardReader boards, IBoardDetector detector, ILogger<JobWatcher> log, bool runOnTimer)
    : BackgroundService
{
    /// <summary>How often the timer looks for companies due a check. Each is checked every CheckEveryHours.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(15);

    // Leaves the first moments after starting to the page.
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);

    private readonly SemaphoreSlim _one = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!runOnTimer) return;
        try
        {
            await Task.Delay(StartDelay, stoppingToken);
            using var timer = new PeriodicTimer(Tick);
            do
            {
                try { await CheckAsync(dueOnly: true, stoppingToken); }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogError(e, "Checking the watched job boards failed");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// Reads the boards of the watched companies (only those due a check when dueOnly, or just one company) and
    /// updates the Found inbox. justRead: that one company's board, when it was read a moment ago.
    /// </summary>
    public async Task<CheckResult> CheckAsync(bool dueOnly, CancellationToken ct, Guid? companyId = null, BoardRead? justRead = null)
    {
        await _one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var settings = await db.SearchSettings.SingleAsync(ct);
            var every = TimeSpan.FromHours(Math.Clamp(settings.CheckEveryHours, 1, 24 * 7));
            var now = DateTime.UtcNow;
            var companies = (await db.WatchedCompanies.OrderBy(c => c.Name).ToListAsync(ct))
                .Where(c => companyId is null || c.Id == companyId)
                .Where(c => !dueOnly || c.LastCheckedUtc is null || now - c.LastCheckedUtc >= every)
                .ToList();
            if (companies.Count == 0) return new(0, 0, 0);

            var tracked = new TrackedJobs(await db.Jobs.AsNoTracking().ToListAsync(ct));
            int newJobs = 0, failed = 0;
            foreach (var company in companies)
            {
                company.LastCheckedUtc = DateTime.UtcNow;
                try
                {
                    var read = justRead ?? await boards.ReadAsync(company.Board, company.Slug, ct);
                    newJobs += await ApplyAsync(db, company, read, tracked, ct);
                    company.LastError = null;
                    company.LastJobCount = read.Jobs.Count;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    failed++;
                    company.LastError = e is BoardException ? e.Message : $"Couldn't read the job board: {e.Message}";
                    log.LogWarning("Couldn't read the job board of {Company} ({Board}/{Slug}): {Error}", company.Name, company.Board, company.Slug, e.Message);
                }
                await db.SaveChangesAsync(ct);
            }
            log.LogInformation("Checked the job boards of {Count} companies: {New} new jobs found, {Failed} failed", companies.Count, newJobs, failed);
            return new(companies.Count, newJobs, failed);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>
    /// Watches the company behind a careers page or job-board link, and checks its board at once.
    /// Throws BoardException with a message for the user when it can't.
    /// </summary>
    public async Task<(WatchedCompany Company, CheckResult Check)> WatchAsync(string input, string? name, CancellationToken ct)
    {
        var found = await detector.DetectAsync(input, ct);
        var read = await boards.ReadAsync(found.Board, found.Slug, ct);

        Guid id;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.WatchedCompanies.AsNoTracking().FirstOrDefaultAsync(c => c.Board == found.Board && c.Slug == found.Slug, ct) is { } existing)
                throw new BoardException($"{existing.Name} is already watched.");
            var company = new WatchedCompany
            {
                Name = name?.Trim() is { Length: > 0 } given ? given : read.CompanyName ?? NameFromSlug(found.Slug),
                Board = found.Board,
                Slug = found.Slug,
                CareersUrl = input.Trim(),
            };
            db.WatchedCompanies.Add(company);
            await db.SaveChangesAsync(ct);
            id = company.Id;
        }

        var check = await CheckAsync(dueOnly: false, ct, id, read);
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return (await db.WatchedCompanies.AsNoTracking().FirstAsync(c => c.Id == id, ct), check);
        }
    }

    /// <summary>
    /// Brings a company's found jobs in line with its board: new jobs go in the inbox, jobs waiting there that
    /// left the board are taken out, and those tracked meanwhile (say, added from the chat) are marked as added or
    /// skipped. Returns how many new jobs went in.
    /// </summary>
    public static async Task<int> ApplyAsync(AppDbContext db, WatchedCompany company, BoardRead read,
        TrackedJobs tracked, CancellationToken ct)
    {
        var known = await db.FoundJobs.Where(f => f.WatchedCompanyId == company.Id).ToDictionaryAsync(f => f.ExternalId, ct);
        var onBoard = new HashSet<string>();
        var added = 0;
        foreach (var job in read.Jobs)
        {
            if (!onBoard.Add(job.ExternalId)) continue;
            known.TryGetValue(job.ExternalId, out var found);
            if (found is { State: not FoundJobState.New }) continue;

            if (tracked.Find(company.Name, job.Role, job.Url, job.ExternalId) is { } trackedJob)
            {
                // Its posting is here anyway, also when its own link can't be read.
                await JobPostings.KeepAsync(db, trackedJob.Id, job.Description, ct);
                if (found is null) continue;
                found.State = trackedJob.Status == JobStatus.Skipped ? FoundJobState.Skipped : FoundJobState.Added;
                found.JobId = trackedJob.Id;
                continue;
            }
            if (found is null)
            {
                found = new FoundJob { WatchedCompanyId = company.Id, ExternalId = job.ExternalId };
                db.FoundJobs.Add(found);
                added++;
            }
            found.Company = company.Name;
            found.Location = job.Location is { } l ? Cut(l, 300) : null;
            found.Url = Cut(job.Url, 2000);
            found.PostedUtc = job.PostedUtc;
            // Without one in the board's list, keep the one read when the user opened the job.
            if (job.Description is not null) found.SetDescription(job.Description);
            found.Workplace = Workplaces.From(job.Workplace, job.Location, found.Description);
            found.Role = Cut(job.Role, 300);
        }

        foreach (var gone in known.Values.Where(f => f.State == FoundJobState.New && !onBoard.Contains(f.ExternalId)))
            db.FoundJobs.Remove(gone);
        return added;
    }

    /// <summary>"acme-labs" -> "Acme Labs", when the board doesn't give the company's name.</summary>
    public static string NameFromSlug(string slug) =>
        string.Join(' ', slug.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

public static class JobSearchSetup
{
    /// <summary>
    /// The job-board readers and the watcher. runOnTimer: read the boards every few hours on its own (the app); off
    /// for the AI connector's mcp command, where the AI asks.
    /// </summary>
    public static IServiceCollection AddJobSearch(this IServiceCollection services, bool runOnTimer)
    {
        services.AddSingleton<IJobBoardReader>(new JobBoardReader(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }));
        services.AddSingleton<IBoardDetector>(new BoardDetector(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }));
        services.AddSingleton<JobMatcher>();
        services.AddSingleton(sp => new JobWatcher(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<IJobBoardReader>(),
            sp.GetRequiredService<IBoardDetector>(), sp.GetRequiredService<ILogger<JobWatcher>>(), runOnTimer));
        if (runOnTimer) services.AddHostedService(sp => sp.GetRequiredService<JobWatcher>());
        services.AddSingleton<IPostingReader>(sp => new PostingReader(PostingReader.PublicOnlyClient(),
            sp.GetRequiredService<IJobBoardReader>(), sp.GetRequiredService<ILogger<PostingReader>>()));
        services.AddSingleton(sp => new PostingFiller(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<IPostingReader>(),
            sp.GetRequiredService<ILogger<PostingFiller>>(), runOnTimer));
        if (runOnTimer) services.AddHostedService(sp => sp.GetRequiredService<PostingFiller>());
        return services;
    }
}
