using JobTracker.Api.Data;
using JobTracker.Api.Models;
using JobTracker.Api.Profile;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Search;

/// <summary>
/// Job search (/api/search): the watched companies, the Found inbox and its filter.
/// The watched boards are read by JobWatcher.
/// </summary>
public static class SearchEndpoints
{
    public record WatchInput(string? Input, string? Name);
    public record SkipInput(string? Reason);
    public record AppliedInput(DateOnly? Applied, string? Resume = null);

    public static void MapSearchEndpoints(this RouteGroupBuilder api)
    {
        var search = api.MapGroup("/search");

        // ---- Watched companies ----

        search.MapGet("/companies", async (AppDbContext db) =>
            (await db.WatchedCompanies.AsNoTracking().OrderBy(c => c.Name).ToListAsync()).Select(CompanyDto));

        // A careers page or a job-board link: finds the board, reads it once and fills the inbox.
        search.MapPost("/companies", async (WatchInput input, JobWatcher watcher, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Input))
                return Results.Problem("Paste the link to the company's careers page or job board.", statusCode: 400);
            try
            {
                var (company, check) = await watcher.WatchAsync(input.Input, input.Name, ct);
                return Results.Ok(new { company = CompanyDto(company), newJobs = check.NewJobs });
            }
            catch (BoardException e)
            {
                return Results.Problem(e.Message, statusCode: 400);
            }
        });

        // Jobs found on its board stay in the list if they were added or skipped; the others go.
        search.MapDelete("/companies/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var company = await db.WatchedCompanies.FindAsync(id);
            if (company is null) return Results.NotFound();
            db.WatchedCompanies.Remove(company);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // "Check now": reads every watched board, whenever it was last read.
        search.MapPost("/check", async (JobWatcher watcher, CancellationToken ct) =>
            await watcher.CheckAsync(dueOnly: false, ct));

        // ---- The Found inbox ----

        // Every job on the watched boards that isn't added or skipped, newest first. The filter is what the request
        // says (nothing: no filter); the page asks for more with "Show more". companyId can be there several times, for several companies.
        search.MapGet("/found", async (AppDbContext db, string? keywords, string? locations, string? exclude, string? workplace, Guid[] companyId, string? sort, int? take, JobMatcher matcher, CancellationToken ct) =>
        {
            var resumes = matcher.Now();
            var list = await FoundJobList.ReadAsync(db, new SearchFilter(keywords, locations, exclude, workplace), companyId, ct);
            var most = Math.Clamp(take ?? 100, 1, 10_000);
            // Best match first; jobs without a percentage last, each group newest first (the order they come in).
            var jobs = sort == "match"
                ? list.Jobs.Select(f => (Job: f, Match: resumes.Match(f))).OrderByDescending(j => j.Match.Percent ?? -1).Take(most).ToList()
                : list.Jobs.Take(most).Select(f => (Job: f, Match: resumes.Match(f))).ToList();
            return new
            {
                list.Total,
                Matching = list.Jobs.Count,
                NotStated = list.LeftOutAsNotStated,
                resumes.HasResume,
                Resumes = resumes.Names,
                Jobs = jobs.Select(j => FoundDto(j.Job, j.Match)),
            };
        });

        // One job, with its whole description and what matches the resume.
        search.MapGet("/found/{id:guid}", async (Guid id, AppDbContext db, JobMatcher matcher, IJobBoardReader boards, CancellationToken ct) =>
        {
            var found = await db.FoundJobs.FirstOrDefaultAsync(f => f.Id == id, ct);
            if (found is null) return Results.NotFound();
            if (found.Description is null && await db.WatchedCompanies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == found.WatchedCompanyId, ct) is { } company)
            {
                try
                {
                    if (await boards.DescribeAsync(company.Board, company.Slug, found.ExternalId, ct) is { } text)
                    {
                        found.SetDescription(text);
                        found.Workplace = Workplaces.From(found.Workplace, found.Location, text);
                        await db.SaveChangesAsync(ct);
                    }
                }
                catch (Exception e) when (e is BoardException or System.Text.Json.JsonException or DbUpdateConcurrencyException)
                {
                    // Shown without its description; the posting's link still works.
                }
            }
            var match = matcher.Now().Match(found);
            return Results.Ok(new { Job = FoundDto(found, match), found.Description, Match = match });
        });

        // For the header button: the jobs that match the filter the user last used.
        search.MapGet("/found/count", async (AppDbContext db, CancellationToken ct) =>
        {
            var settings = await db.SearchSettings.AsNoTracking().SingleAsync(ct);
            return new { count = (await FoundJobList.ReadAsync(db, new SearchFilter(settings), [], ct)).Jobs.Count };
        });

        search.MapPost("/found/{id:guid}/add", async (Guid id, AppDbContext db, CancellationToken ct) =>
            await FoundJobActions.AddAsync(db, id, ct) is { } job ? Results.Ok(job) : Results.NotFound());

        // The user sent the application on the company's site (Job Tracker can't send it). Applied: the day, by their clock.
        search.MapPost("/found/{id:guid}/applied", async (Guid id, AppliedInput input, AppDbContext db, ResumeStore store, CancellationToken ct) =>
            await FoundJobActions.AppliedAsync(db, id, input.Applied ?? DateOnly.FromDateTime(DateTime.Now), store.Find(input.Resume)?.Name, ct) is { } job
                ? Results.Ok(job) : Results.NotFound());

        search.MapPost("/found/{id:guid}/skip", async (Guid id, SkipInput input, AppDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Reason))
                return Results.Problem("Say why you're skipping it, so later searches can learn from it.", statusCode: 400);
            return await FoundJobActions.SkipAsync(db, id, input.Reason, ct) is { } job ? Results.Ok(job) : Results.NotFound();
        });

        // ---- The filter last used, and how often to check ----

        search.MapGet("/settings", async (AppDbContext db) =>
            await db.SearchSettings.AsNoTracking().SingleAsync());

        search.MapPut("/settings", async (SearchSettingsInput input, AppDbContext db) =>
        {
            var settings = await db.SearchSettings.SingleAsync();
            settings.Keywords = Join(input.Keywords);
            settings.Locations = Join(input.Locations);
            settings.Exclude = Join(input.Exclude);
            if (input.Workplace is not null) settings.Workplace = SearchFilter.WorkplaceChoice(input.Workplace);
            if (input.CheckEveryHours is { } hours) settings.CheckEveryHours = Math.Clamp(hours, 1, 24 * 7);
            await db.SaveChangesAsync();
            return Results.Ok(settings);
        });
    }

    /// <summary>A watched company for the page, with the board's name to show.</summary>
    public static object CompanyDto(WatchedCompany c) => new
    {
        c.Id,
        c.Name,
        c.Board,
        BoardLabel = JobBoardReader.Label(c.Board),
        c.Slug,
        // Only the jobs there are read, e.g. "Israel"; null for everywhere.
        Location = c.Board == JobBoardKind.Eightfold ? EightfoldSite.FromSlug(c.Slug)?.Location : null,
        c.CareersUrl,
        c.AddedUtc,
        c.LastCheckedUtc,
        c.LastError,
        c.LastJobCount,
    };

    /// <summary>A found job for the page: all but the whole description.</summary>
    private static object FoundDto(FoundJob f, JobMatch match) => new
    {
        f.Id,
        f.Company,
        f.Role,
        f.Location,
        f.Workplace,
        f.Url,
        f.PostedUtc,
        f.Snippet,
        f.FoundUtc,
        Match = match.Percent,
        match.Resume,
    };

    /// <summary>A comma-separated setting, tidied: "a ,b,, c" -> "a, b, c".</summary>
    private static string Join(string? setting) => string.Join(", ", SearchFilter.List(setting));
}
