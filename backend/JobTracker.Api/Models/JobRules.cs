namespace JobTracker.Api.Models;

/// <summary>How a JobInput is checked and copied onto a Job (used by the API and the AI connector).</summary>
public static class JobRules
{
    /// <summary>Longest commute accepted, in minutes (a whole day).</summary>
    public const int MaxCommuteMinutes = 24 * 60;

    /// <summary>The problems with the input by field, or null if it can be saved.</summary>
    public static Dictionary<string, string[]>? Validate(JobInput i)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(i.Company) && string.IsNullOrWhiteSpace(i.Role))
            errors["company"] = ["Company or role is required."];
        CheckCommute(errors, "car", "Car", i.CarMin, i.CarMax);
        CheckCommute(errors, "transit", "Transit", i.TransitMin, i.TransitMax);
        return errors.Count > 0 ? errors : null;
    }

    /// <summary>All the problems as one readable sentence, for the AI app.</summary>
    public static string Describe(Dictionary<string, string[]> errors) =>
        string.Join(" ", errors.Values.SelectMany(m => m));

    private static void CheckCommute(Dictionary<string, string[]> errors, string key, string label, int? min, int? max)
    {
        foreach (var (field, value) in new[] { ($"{key}Min", min), ($"{key}Max", max) })
            if (value is < 0 or > MaxCommuteMinutes)
                errors[field] = [$"{label} minutes must be between 0 and {MaxCommuteMinutes}."];
        if (min is { } lo && max is { } hi && lo > hi && !errors.ContainsKey($"{key}Min") && !errors.ContainsKey($"{key}Max"))
            errors[$"{key}Max"] = [$"{label} max ({hi} min) is less than {label.ToLowerInvariant()} min ({lo} min)."];
    }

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
        job.Resume = Clean(i.Resume);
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
