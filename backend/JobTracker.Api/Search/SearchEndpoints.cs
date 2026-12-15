using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Search;

/// <summary>
/// Job search (/api/search): the watched companies, the Found inbox and what to look for.
/// The watched boards are read by JobWatcher.
/// </summary>
public static class SearchEndpoints
{
    public record WatchInput(string? Input, string? Name);
    public record SkipInput(string? Reason);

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

        search.MapGet("/found", async (AppDbContext db) =>
            await db.FoundJobs.AsNoTracking()
                .Where(f => f.State == FoundJobState.New)
                .OrderByDescending(f => f.FoundUtc).ThenByDescending(f => f.PostedUtc)
                .ToListAsync());

        search.MapGet("/found/count", async (AppDbContext db) =>
            new { count = await db.FoundJobs.CountAsync(f => f.State == FoundJobState.New) });

        search.MapPost("/found/{id:guid}/add", async (Guid id, AppDbContext db, CancellationToken ct) =>
            await FoundJobActions.AddAsync(db, id, ct) is { } job ? Results.Ok(job) : Results.NotFound());

        search.MapPost("/found/{id:guid}/skip", async (Guid id, SkipInput input, AppDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Reason))
                return Results.Problem("Say why you're skipping it, so later searches can learn from it.", statusCode: 400);
            return await FoundJobActions.SkipAsync(db, id, input.Reason, ct) is { } job ? Results.Ok(job) : Results.NotFound();
        });

        // ---- What to look for ----

        search.MapGet("/settings", async (AppDbContext db) =>
            await db.SearchSettings.AsNoTracking().SingleAsync());

        search.MapPut("/settings", async (SearchSettingsInput input, AppDbContext db) =>
        {
            var settings = await db.SearchSettings.SingleAsync();
            settings.Keywords = Join(input.Keywords);
            settings.Locations = Join(input.Locations);
            settings.Exclude = Join(input.Exclude);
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
        c.CareersUrl,
        c.AddedUtc,
        c.LastCheckedUtc,
        c.LastError,
        c.LastJobCount,
    };

    /// <summary>A comma-separated setting, tidied: "a ,b,, c" -> "a, b, c".</summary>
    private static string Join(string? setting) => string.Join(", ", SearchFilter.List(setting));
}
