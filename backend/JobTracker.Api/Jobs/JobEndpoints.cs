using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Jobs;

/// <summary>
/// The page's job list (/api/jobs) and the "leaving between" setting (/api/settings).
/// The job classes stay in Models/: the database migrations refer to them by that namespace.
/// </summary>
public static class JobEndpoints
{
    public static void MapJobEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/jobs", async (AppDbContext db) =>
            await db.Jobs.AsNoTracking().OrderByDescending(j => j.UpdatedUtc).ToListAsync());

        api.MapGet("/jobs/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id) is { } job
                ? Results.Ok(job)
                : Results.NotFound());

        api.MapPost("/jobs", async (JobInput input, AppDbContext db) =>
        {
            if (JobRules.Validate(input) is { } errors) return Results.ValidationProblem(errors);

            var job = new Job();
            JobRules.Apply(job, input);
            db.Jobs.Add(job);
            await db.SaveChangesAsync();
            return Results.Created($"/api/jobs/{job.Id}", job);
        });

        api.MapPut("/jobs/{id:guid}", async (Guid id, JobInput input, HttpRequest request, AppDbContext db) =>
        {
            if (JobRules.Validate(input) is { } errors) return Results.ValidationProblem(errors);

            var job = await db.Jobs.FindAsync(id);
            if (job is null) return Results.NotFound();

            // The page sends the version it opened (If-Match: "<updatedUtc>"). If the job changed since,
            // for example because the user's AI app updated it, don't overwrite that: return the current job.
            if (JobRules.IsStale(request.Headers.IfMatch, job)) return Results.Conflict(job);

            JobRules.Apply(job, input);
            await db.SaveChangesAsync();
            return Results.Ok(job);
        });

        api.MapDelete("/jobs/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            var job = await db.Jobs.FindAsync(id);
            if (job is null) return Results.NotFound();

            db.Jobs.Remove(job);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ---- Settings (the "leaving between" window) ----

        api.MapGet("/settings", async (AppDbContext db) =>
            await db.Settings.AsNoTracking().FirstAsync());

        api.MapPut("/settings", async (SettingsInput input, AppDbContext db) =>
        {
            if (!IsTime(input.LeaveFrom) || !IsTime(input.LeaveTo))
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["leave"] = ["Times must look like HH:mm."]
                });

            var settings = await db.Settings.FirstAsync();
            settings.LeaveFrom = input.LeaveFrom;
            settings.LeaveTo = input.LeaveTo;
            await db.SaveChangesAsync();
            return Results.Ok(settings);
        });
    }

    private static bool IsTime(string? s) => TimeOnly.TryParseExact(s, "HH:mm", out _);
}
