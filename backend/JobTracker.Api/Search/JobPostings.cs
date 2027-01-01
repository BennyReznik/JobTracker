using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Search;

/// <summary>
/// Keeps the posting texts of tracked jobs. They come from several places at the same time (the user, their AI, a job
/// board being read, the job's link), so each save is one statement that decides by itself what it may replace.
/// What the user or their AI gave is never replaced by what a link says.
/// </summary>
public static class JobPostings
{
    /// <summary>Longer texts are cut; real postings are a tenth of this.</summary>
    public const int MaxChars = 60_000;

    /// <summary>A link that gives no text is tried this often, a day apart, as a site can be down for a while.</summary>
    public const int MostTries = 3;
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromDays(1);

    /// <summary>What the user or their AI gave. Empty removes the text, and the link isn't read again.</summary>
    public static async Task SetAsync(AppDbContext db, Guid jobId, string? text, CancellationToken ct)
    {
        var clean = Clean(text);
        var tries = clean is null ? MostTries : 0;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO JobPostings (JobId, Text, Url, Tries, UpdatedUtc)
            SELECT Id, {clean}, CASE WHEN {clean} IS NULL THEN Url END, {tries}, {DateTime.UtcNow} FROM Jobs WHERE Id = {jobId}
            ON CONFLICT (JobId) DO UPDATE SET Text = excluded.Text, Url = excluded.Url, Tries = excluded.Tries, UpdatedUtc = excluded.UpdatedUtc
            """, ct);
    }

    /// <summary>The text a watched job board gives for a job that is already tracked; only if it has none yet.</summary>
    public static async Task KeepAsync(AppDbContext db, Guid jobId, string? text, CancellationToken ct)
    {
        if (Clean(text) is not { } clean) return;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO JobPostings (JobId, Text, Url, Tries, UpdatedUtc)
            SELECT Id, {clean}, NULL, 0, {DateTime.UtcNow} FROM Jobs WHERE Id = {jobId}
            ON CONFLICT (JobId) DO UPDATE SET Text = excluded.Text, Url = NULL, Tries = 0, UpdatedUtc = excluded.UpdatedUtc
            WHERE JobPostings.Text IS NULL
            """, ct);
    }

    /// <summary>What reading the job's link gave; null when there was no posting. A text it already has is kept then.</summary>
    public static async Task ReadAsync(AppDbContext db, Guid jobId, string url, string? text, CancellationToken ct)
    {
        var clean = Clean(text);
        var tries = clean is null ? 1 : 0;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO JobPostings (JobId, Text, Url, Tries, UpdatedUtc)
            SELECT Id, {clean}, {url}, {tries}, {DateTime.UtcNow} FROM Jobs WHERE Id = {jobId}
            ON CONFLICT (JobId) DO UPDATE SET
                Text = COALESCE(excluded.Text, JobPostings.Text),
                Tries = CASE WHEN excluded.Text IS NULL AND JobPostings.Url = excluded.Url THEN JobPostings.Tries + 1 ELSE excluded.Tries END,
                Url = excluded.Url,
                UpdatedUtc = excluded.UpdatedUtc
            WHERE JobPostings.Text IS NULL OR JobPostings.Url IS NOT NULL
            """, ct);
    }

    /// <summary>The jobs whose link is still to be read: never tried, changed since, or due another try. Not the skipped ones.</summary>
    public static async Task<List<(Guid Id, string Role, string Url)>> ToReadAsync(AppDbContext db, CancellationToken ct)
    {
        var before = DateTime.UtcNow - TryAgainAfter;
        var jobs = await (
            from job in db.Jobs.AsNoTracking()
            where job.Url != null && job.Status != JobStatus.Skipped
            join p in db.JobPostings.AsNoTracking() on job.Id equals p.JobId into postings
            from posting in postings.DefaultIfEmpty()
            where posting == null
                || (posting.Url != job.Url && (posting.Url != null || posting.Text == null))
                || (posting.Text == null && posting.Tries < MostTries && posting.UpdatedUtc < before)
            orderby job.UpdatedUtc descending
            select new { job.Id, job.Role, job.Url }).ToListAsync(ct);
        return jobs.Select(j => (j.Id, j.Role, j.Url!)).ToList();
    }

    public static string? Clean(string? text) =>
        Text.Clean(text) is { } clean ? clean.Length <= MaxChars ? clean : clean[..MaxChars] : null;
}
