using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Search;

/// <summary>The found jobs waiting to be added or skipped: how many there are, and those that match a filter, newest first.</summary>
public record FoundJobList(int Total, IReadOnlyList<FoundJob> Jobs, int LeftOutAsNotStated)
{
    /// <summary>Total counts the waiting jobs of the companies asked for; none asked for means all watched companies.</summary>
    public static async Task<FoundJobList> ReadAsync(AppDbContext db, SearchFilter filter, IReadOnlyCollection<Guid> companyIds, CancellationToken ct)
    {
        var waiting = await db.FoundJobs.AsNoTracking()
            .Where(f => f.State == FoundJobState.New && (companyIds.Count == 0 || companyIds.Contains(f.WatchedCompanyId)))
            .ToListAsync(ct);
        return new(waiting.Count, waiting
            .Where(filter.Matches)
            .OrderByDescending(f => f.PostedUtc ?? f.FoundUtc).ThenBy(f => f.Company).ThenBy(f => f.Role)
            .ToList(), waiting.Count(filter.LeftOutAsNotStated));
    }
}
