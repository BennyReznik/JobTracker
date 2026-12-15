using System.Text.RegularExpressions;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>
/// Which of a board's jobs to show: those matching the "What to look for" settings that aren't tracked already.
/// </summary>
public sealed class SearchFilter
{
    private readonly Regex? _keywords;
    private readonly string[] _locations;
    private readonly bool _remoteWanted;
    private readonly Regex? _exclude;

    public SearchFilter(SearchSettings settings)
    {
        _keywords = WordsPattern(List(settings.Keywords));
        _locations = List(settings.Locations).Where(l => !IsRemote(l)).ToArray();
        _remoteWanted = List(settings.Locations).Any(IsRemote);
        _exclude = WordsPattern(List(settings.Exclude));
    }

    /// <summary>
    /// A job matches when its role or description has one of the keywords, its location has one of the places
    /// (or it's remote and "remote" is one of them), and its role has none of the words to exclude.
    /// Settings left empty let every job through.
    /// </summary>
    public bool Matches(BoardJob job)
    {
        if (_exclude is not null && _exclude.IsMatch(job.Role)) return false;
        if (_keywords is not null && !_keywords.IsMatch(job.Role) && !_keywords.IsMatch(job.Description ?? "")) return false;
        if (_locations.Length == 0 && !_remoteWanted) return true;
        var location = job.Location ?? "";
        return _locations.Any(l => location.Contains(l, StringComparison.OrdinalIgnoreCase))
            || (_remoteWanted && (job.Remote == true || IsRemote(location)));
    }

    /// <summary>The comma-separated items of a setting, trimmed, without empty ones.</summary>
    public static string[] List(string? setting) =>
        (setting ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsRemote(string text) => text.Contains("remote", StringComparison.OrdinalIgnoreCase);

    /// <summary>Any of the words, as whole words: "Java" doesn't match "JavaScript"; ".NET" and "C#" work as written.</summary>
    private static Regex? WordsPattern(string[] words) =>
        words.Length == 0 ? null
            : new Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join("|", words.Select(Regex.Escape)) + @")(?![\p{L}\p{N}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

/// <summary>A job in the list: its id and status.</summary>
public record TrackedJob(Guid Id, JobStatus Status);

/// <summary>The jobs already in the list, to keep them out of the inbox: by link, and by company and role.</summary>
public sealed class TrackedJobs
{
    private readonly Dictionary<string, TrackedJob> _byUrl = [];
    private readonly Dictionary<string, TrackedJob> _byName = [];

    public TrackedJobs(IEnumerable<Job> jobs)
    {
        foreach (var job in jobs)
        {
            var entry = new TrackedJob(job.Id, job.Status);
            if (UrlKey(job.Url) is { } url) _byUrl.TryAdd(url, entry);
            _byName.TryAdd(NameKey(job.Company, job.Role), entry);
        }
    }

    /// <summary>The tracked job that is this found job, or null.</summary>
    public TrackedJob? Find(string company, string role, string? url) =>
        UrlKey(url) is { } u && _byUrl.TryGetValue(u, out var byUrl) ? byUrl
        : _byName.TryGetValue(NameKey(company, role), out var byName) ? byName
        : null;

    private static string? UrlKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var key = url.Trim().ToLowerInvariant();
        key = key.StartsWith("https://") ? key[8..] : key.StartsWith("http://") ? key[7..] : key;
        if (key.StartsWith("www.")) key = key[4..];
        return key.TrimEnd('/');
    }

    private static string NameKey(string company, string role) =>
        Regex.Replace($"{company.Trim()}|{role.Trim()}".ToLowerInvariant(), @"\s+", " ");
}
