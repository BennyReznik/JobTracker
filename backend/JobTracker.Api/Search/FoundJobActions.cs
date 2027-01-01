using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Search;

/// <summary>Adding or skipping a found job (used by the page and the AI connector). Both make it a tracked job.</summary>
public static class FoundJobActions
{
    /// <summary>Adds a found job to the list as Wishlist. Already added or skipped: the job it became.</summary>
    public static async Task<Job?> AddAsync(AppDbContext db, Guid id, CancellationToken ct) =>
        await TrackAsync(db, id, JobStatus.Wishlist, null, null, null, ct);

    /// <summary>The user applied: adds it to the list as Applied on that day. Saved as Wishlist before: that one is now Applied. resume: the one sent, if the user said.</summary>
    public static async Task<Job?> AppliedAsync(AppDbContext db, Guid id, DateOnly applied, string? resume, CancellationToken ct)
    {
        var job = await TrackAsync(db, id, JobStatus.Applied, null, applied, resume, ct);
        if (job is not { Status: JobStatus.Wishlist }) return job;
        job.Status = JobStatus.Applied;
        job.Applied = applied;
        job.Resume = resume ?? job.Resume;
        job.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return job;
    }

    /// <summary>Adds a found job to the list as Skipped, with the reason in its notes, so it's known why later.</summary>
    public static async Task<Job?> SkipAsync(AppDbContext db, Guid id, string reason, CancellationToken ct) =>
        await TrackAsync(db, id, JobStatus.Skipped, reason.Trim(), null, null, ct);

    private static async Task<Job?> TrackAsync(AppDbContext db, Guid id, JobStatus status, string? reason, DateOnly? applied, string? resume, CancellationToken ct)
    {
        var found = await db.FoundJobs.FirstOrDefaultAsync(f => f.Id == id, ct);
        if (found is null) return null;
        if (found.JobId is { } jobId && await db.Jobs.FindAsync([jobId], ct) is { } existing)
            return existing;

        var company = await db.WatchedCompanies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == found.WatchedCompanyId, ct);
        var source = $"Found on {found.Company}'s {(company is null ? "" : JobBoardReader.Label(company.Board) + " ")}job board on {found.FoundUtc.ToLocalTime():yyyy-MM-dd}.";
        var notes = string.Join("\n\n", new[]
        {
            reason is null ? null : $"Skipped: {reason}",
            source,
            found.Snippet,
        }.Where(p => !string.IsNullOrWhiteSpace(p)));

        var job = new Job();
        JobRules.Apply(job, new JobInput(found.Company, found.Role, status, applied, null, null, found.Url, notes, found.Location,
            null, null, null, null, null, null, resume));
        db.Jobs.Add(job);
        if (JobPostings.Clean(found.Description) is { } posting) db.JobPostings.Add(new JobPosting { JobId = job.Id, Text = posting });
        found.State = status == JobStatus.Skipped ? FoundJobState.Skipped : FoundJobState.Added;
        found.JobId = job.Id;
        await db.SaveChangesAsync(ct);
        return job;
    }
}
