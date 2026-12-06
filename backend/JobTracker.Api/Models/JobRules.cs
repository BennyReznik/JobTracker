namespace JobTracker.Api.Models;

/// <summary>How a JobInput is checked and copied onto a Job (used by the API and the AI connector).</summary>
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

    /// <summary>
    /// True when the caller edited an older version of the job: the If-Match value (the job's updatedUtc
    /// when it was opened) no longer matches. Without If-Match, or with "*", the save always goes through.
    /// </summary>
    public static bool IsStale(IEnumerable<string?> ifMatch, Job job)
    {
        var tags = ifMatch.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!.Trim()).ToList();
        if (tags.Count == 0 || tags.Contains("*")) return false;
        return !tags.Any(t =>
            DateTime.TryParse(t.Trim('"'), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var opened)
            && opened.Ticks == job.UpdatedUtc.Ticks);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
