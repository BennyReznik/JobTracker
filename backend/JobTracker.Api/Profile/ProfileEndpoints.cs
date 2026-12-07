namespace JobTracker.Api.Profile;

/// <summary>"About you" (/api/profile) and the resume (/api/resume), which AI apps read through the connector.</summary>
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

        // ---- Resume (read by AI apps to judge fit and draft cover letters) ----

        api.MapGet("/resume", (ResumeStore store) => ResumeDto(store.Get()));

        // Upload a .pdf, .docx, .txt or .md file; only its text is kept.
        api.MapPost("/resume/upload", async (IFormFile file, ResumeStore store) =>
        {
            if (file.Length > 10 * 1024 * 1024)
                return Results.Problem("The file is larger than 10 MB.", statusCode: 400);
            try
            {
                await using var s = file.OpenReadStream();
                var text = ResumeStore.ExtractText(file.FileName, s);
                return Results.Ok(ResumeDto(store.Set(file.FileName, text)));
            }
            catch (InvalidDataException ex)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }
        }).DisableAntiforgery();

        // Paste or edit the text.
        api.MapPut("/resume", (ResumeTextDto input, ResumeStore store) =>
        {
            try
            {
                return Results.Ok(ResumeDto(store.Set(input.FileName ?? "Pasted text", input.Text ?? "")));
            }
            catch (InvalidDataException ex)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }
        });

        api.MapDelete("/resume", (ResumeStore store) =>
        {
            store.Clear();
            return Results.NoContent();
        });
    }

    private static object ResumeDto(ResumeStore.Resume? r) => r is null
        ? new { hasResume = false }
        : new { hasResume = true, r.FileName, r.SavedUtc, Words = r.Text.Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length, r.Text };
}

public record ProfileDto(string? Profile);
public record ResumeTextDto(string? FileName, string? Text);
