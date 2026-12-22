using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Jobs;

/// <summary>
/// The page's job list (/api/jobs) and the page's settings (/api/settings).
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

        // "Remind me later": count the days without a response from today for these jobs. It isn't a change to the
        // job itself, so it stays where it is in the list and an open Edit window can still be saved.
        api.MapPost("/jobs/remind-later", async (JobIdsInput input, AppDbContext db) =>
        {
            var ids = input.Ids ?? [];
            var today = DateOnly.FromDateTime(DateTime.Now);
            await db.Jobs.Where(j => ids.Contains(j.Id)).ExecuteUpdateAsync(s => s.SetProperty(j => j.RemindFrom, today));
            return Results.Ok(new { remindFrom = today });
        });

        // Closes these jobs as "No response", after the page asked about them. Only the ones still on Applied: the
        // page may be out of date, and an answer that came in the meantime counts. Returns the jobs as they are now.
        api.MapPost("/jobs/no-response", async (JobIdsInput input, AppDbContext db) =>
        {
            var ids = input.Ids ?? [];
            var jobs = await db.Jobs.Where(j => ids.Contains(j.Id)).ToListAsync();
            foreach (var job in jobs.Where(j => j.Status == JobStatus.Applied))
            {
                job.Status = JobStatus.NoResponse;
                job.UpdatedUtc = DateTime.UtcNow;
            }
            await db.SaveChangesAsync();
            return Results.Ok(jobs);
        });

        // ---- Settings (the "leaving between" window, and when to remind about jobs without a response) ----

        api.MapGet("/settings", async (AppDbContext db) =>
            await db.Settings.AsNoTracking().FirstAsync());

        api.MapPut("/settings", async (SettingsInput input, AppDbContext db) =>
        {
            if (!IsTime(input.LeaveFrom) || !IsTime(input.LeaveTo))
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["leave"] = ["Times must look like HH:mm."]
                });

            if (input.RemindAfterDays is < 0 or > MaxRemindDays)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["remindAfterDays"] = [$"Days must be between 0 (never) and {MaxRemindDays}."]
                });

            var settings = await db.Settings.FirstAsync();
            settings.LeaveFrom = input.LeaveFrom;
            settings.LeaveTo = input.LeaveTo;
            settings.RemindAfterDays = input.RemindAfterDays ?? settings.RemindAfterDays;
            await db.SaveChangesAsync();
            return Results.Ok(settings);
        });
    }

    private const int MaxRemindDays = 365;

    private static bool IsTime(string? s) => TimeOnly.TryParseExact(s, "HH:mm", out _);
}
