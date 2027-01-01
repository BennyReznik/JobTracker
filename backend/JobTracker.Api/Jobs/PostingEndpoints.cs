using JobTracker.Api.Data;
using JobTracker.Api.Models;
using JobTracker.Api.Search;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Jobs;

/// <summary>The postings of tracked jobs and how well each matches the resumes. Apart from /api/jobs, which AI apps and the page read and write whole.</summary>
public static class PostingEndpoints
{
    public record PostingInput(string? Text);

    public static void MapPostingEndpoints(this RouteGroupBuilder api)
    {
        // For the cards: the percentage of every job that has one, and how many links are still being read.
        api.MapGet("/jobs/matches", async (AppDbContext db, JobMatcher matcher, PostingFiller filler, CancellationToken ct) =>
        {
            var resumes = matcher.Now();
            var postings = await (
                from posting in db.JobPostings.AsNoTracking()
                where posting.Text != null
                join job in db.Jobs.AsNoTracking() on posting.JobId equals job.Id
                select new { job.Id, job.Role, job.Resume, posting.Text }).ToListAsync(ct);
            return new
            {
                Matches = postings.Select(p => (p.Id, Match: resumes.Match(p.Id, p.Role, p.Text, p.Resume)))
                    .Where(m => m.Match.Percent is not null)
                    .ToDictionary(m => m.Id, m => new { m.Match.Percent, m.Match.Resume }),
                Reading = filler.Runs ? (await JobPostings.ToReadAsync(db, ct)).Count : 0,
            };
        });

        api.MapGet("/jobs/{id:guid}/posting", async (Guid id, AppDbContext db, JobMatcher matcher, CancellationToken ct) =>
            await ReadAsync(db, matcher, id, ct));

        // Pasted by the user. Doesn't count as a change of the job: the list keeps its order.
        api.MapPut("/jobs/{id:guid}/posting", async (Guid id, PostingInput input, AppDbContext db, JobMatcher matcher, CancellationToken ct) =>
        {
            await JobPostings.SetAsync(db, id, input.Text, ct);
            return await ReadAsync(db, matcher, id, ct);
        });
    }

    private static async Task<IResult> ReadAsync(AppDbContext db, JobMatcher matcher, Guid id, CancellationToken ct)
    {
        if (await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct) is not { } job) return Results.NotFound();
        var posting = await db.JobPostings.AsNoTracking().FirstOrDefaultAsync(p => p.JobId == id, ct);
        return Results.Ok(new
        {
            posting?.Text,
            // The link was tried and gave no posting, so the page can say why there's no percentage.
            LinkFailed = posting is { Text: null, Url: not null } && posting.Url == job.Url,
            Match = matcher.Now().Match(id, job.Role, posting?.Text, job.Resume),
        });
    }
}
