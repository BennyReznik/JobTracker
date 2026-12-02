namespace JobTracker.Api.Models;

/// <summary>How a JobInput is checked and copied onto a Job (used by the API, the chat and the connector).</summary>
public static class JobRules
{
    public static Dictionary<string, string[]>? Validate(JobInput i) =>
        string.IsNullOrWhiteSpace(i.Company) && string.IsNullOrWhiteSpace(i.Role)
            ? new() { ["company"] = ["Company or role is required."] }
            : null;

    public static void Apply(Job job, JobInput i)
    {
        job.Company = i.Company?.Trim() ?? "";
        job.Role = i.Role?.Trim() ?? "";
        job.Status = i.Status;
        job.Applied = i.Applied;
        job.NextStep = Clean(i.NextStep);
        job.NextDate = i.NextDate;
        job.Url = Clean(i.Url);
        job.Notes = i.Notes;
        job.Location = Clean(i.Location);
        job.CarMin = i.CarMin;
        job.CarMax = i.CarMax;
        job.CarNote = Clean(i.CarNote);
        job.TransitMin = i.TransitMin;
        job.TransitMax = i.TransitMax;
        job.TransitNote = Clean(i.TransitNote);
        job.UpdatedUtc = DateTime.UtcNow;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
