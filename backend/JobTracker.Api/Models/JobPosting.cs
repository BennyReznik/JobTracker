namespace JobTracker.Api.Models;

/// <summary>
/// The text of a tracked job's posting, for the match percentage. In a table of its own, so the job list and the AI
/// connector don't carry it around. Saved by the methods in Search/JobPostings.cs.
/// </summary>
public class JobPosting
{
    public Guid JobId { get; set; }
    /// <summary>Plain text; null when the job's link was tried and gave none, or the user removed it.</summary>
    public string? Text { get; set; }
    /// <summary>The link it was read (or tried) from; null when the text came another way: the user, their AI or a watched job board.</summary>
    public string? Url { get; set; }
    /// <summary>How often the link was tried without finding the text.</summary>
    public int Tries { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
