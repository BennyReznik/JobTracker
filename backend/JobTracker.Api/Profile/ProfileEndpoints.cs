using JobTracker.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Profile;

/// <summary>"About you" (/api/profile) and the resumes (/api/resumes), which AI apps read through the connector.</summary>
public static class ProfileEndpoints
{
    public static void MapProfileEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/profile", (ProfileStore store) => new ProfileDto(store.Get()));

        api.MapPut("/profile", (ProfileDto input, ProfileStore store) =>
        {
            store.Set(input.Profile);
            return Results.Ok(new ProfileDto(store.Get()));
        });

        // ---- Resumes (for the match percentage, and read by AI apps to judge fit and draft cover letters) ----

        api.MapGet("/resumes", (ResumeStore store) => store.All().Select(ResumeDto));

        // Upload a .pdf, .docx, .txt or .md file; only its text is kept. replace: the resume whose file this is now.
        api.MapPost("/resumes/upload", async (IFormFile file, Guid? replace, ResumeStore store) =>
        {
            if (file.Length > 10 * 1024 * 1024)
                return Results.Problem("The file is larger than 10 MB.", statusCode: 400);
            return await Checked(async () =>
            {
                await using var s = file.OpenReadStream();
                var text = ResumeStore.ExtractText(file.FileName, s);
                if (replace is not { } id) return Results.Ok(ResumeDto(store.Add(null, file.FileName, text)));
                return store.Update(id, null, file.FileName, text) is { } u ? Results.Ok(ResumeDto(u.After)) : Results.NotFound();
            });
        }).DisableAntiforgery();

        // Pasted text.
        api.MapPost("/resumes", (ResumeInput input, ResumeStore store) =>
            Checked(() => Task.FromResult(Results.Ok(ResumeDto(store.Add(input.Name, "Pasted text", input.Text ?? ""))))));

        // Change the name, the text or both. Jobs that say this resume was sent follow a new name.
        api.MapPut("/resumes/{id:guid}", (Guid id, ResumeInput input, ResumeStore store, AppDbContext db, CancellationToken ct) =>
            Checked(async () =>
            {
                if (store.Update(id, input.Name, null, input.Text) is not var (before, after)) return Results.NotFound();
                if (before.Name != after.Name)
                    await db.Jobs.Where(j => j.Resume == before.Name).ExecuteUpdateAsync(s => s.SetProperty(j => j.Resume, after.Name), ct);
                return Results.Ok(ResumeDto(after));
            }));

        // Jobs it was sent to keep its name: that's still what was sent.
        api.MapDelete("/resumes/{id:guid}", (Guid id, ResumeStore store) =>
        {
            store.Remove(id);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> Checked(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(ex.Message, statusCode: 400);
        }
    }

    private static object ResumeDto(ResumeStore.Resume r) => new
    {
        r.Id, r.Name, r.FileName, r.SavedUtc,
        Words = r.Text.Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length,
        r.Text,
    };
}

public record ProfileDto(string? Profile);
public record ResumeInput(string? Name, string? Text);
