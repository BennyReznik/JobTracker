namespace JobTracker.Api.Models;

/// <summary>The hiring systems whose public job lists Job Tracker can read (see Search/JobBoards.cs).</summary>
public enum JobBoardKind
{
    Greenhouse,
    Lever,
    Ashby,
    SmartRecruiters,
}

/// <summary>A company whose job board Job Tracker reads every few hours (see Search/JobWatcher.cs).</summary>
public class WatchedCompany
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public JobBoardKind Board { get; set; }
    /// <summary>The company's id on its board, such as "stripe" in boards.greenhouse.io/stripe.</summary>
    public string Slug { get; set; } = "";
    /// <summary>What the user pasted: a careers page or a job-board link.</summary>
    public string? CareersUrl { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastCheckedUtc { get; set; }
    /// <summary>Why the last check failed, in words for the page; null when it worked.</summary>
    public string? LastError { get; set; }
    /// <summary>How many jobs the board listed at the last check (all of them, not only matches).</summary>
    public int? LastJobCount { get; set; }
}

/// <summary>
/// Where a found job is: waiting in the inbox, added to the list, or skipped. A job waiting in the inbox that
/// leaves its board is removed; added and skipped ones are kept, so the same job isn't found again.
/// </summary>
public enum FoundJobState
{
    New,
    Added,
    Skipped,
}

/// <summary>A job from a watched company's board that matched the search, waiting to be added or skipped.</summary>
public class FoundJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WatchedCompanyId { get; set; }
    /// <summary>The job's id on its board, so the same job is found only once.</summary>
    public string ExternalId { get; set; } = "";
    public string Company { get; set; } = "";
    public string Role { get; set; } = "";
    public string? Location { get; set; }
    public bool? Remote { get; set; }
    public string Url { get; set; } = "";
    public DateTime? PostedUtc { get; set; }
    /// <summary>The start of the description, as plain text.</summary>
    public string? Snippet { get; set; }
    public DateTime FoundUtc { get; set; } = DateTime.UtcNow;
    public FoundJobState State { get; set; } = FoundJobState.New;
    /// <summary>The tracked job it became when added or skipped.</summary>
    public Guid? JobId { get; set; }
}

/// <summary>
/// Single-row table: what to look for on the watched boards. Each list is comma-separated; an empty list
/// lets every job through.
/// </summary>
public class SearchSettings
{
    public int Id { get; set; } = 1;
    /// <summary>Words in the role or description, any of them (such as "backend, .NET").</summary>
    public string Keywords { get; set; } = "";
    /// <summary>Places, any of them ("remote" matches remote jobs too).</summary>
    public string Locations { get; set; } = "";
    /// <summary>Words that drop a job when its role contains them (such as "senior staff, intern").</summary>
    public string Exclude { get; set; } = "";
    public int CheckEveryHours { get; set; } = 6;
}

public record SearchSettingsInput(string? Keywords, string? Locations, string? Exclude, int? CheckEveryHours);
