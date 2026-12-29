using System.Text.RegularExpressions;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>
/// The filter on the found jobs: keywords, places and words to leave out. Every job on the watched boards is kept;
/// this only chooses which ones to show.
/// </summary>
public sealed class SearchFilter
{
    private readonly Regex? _keywords;
    private readonly string[] _locations;
    private readonly bool _remoteWanted;
    private readonly Regex? _exclude;
    private readonly string _workplace;

    /// <summary>The filter the user last used.</summary>
    public SearchFilter(SearchSettings settings) : this(settings.Keywords, settings.Locations, settings.Exclude, settings.Workplace) { }

    public SearchFilter(string? keywords, string? locations, string? exclude, string? workplace = null)
    {
        _workplace = WorkplaceChoice(workplace);
        _keywords = WordsPattern(List(keywords));
        _locations = List(locations).Where(l => !IsRemote(l)).ToArray();
        _remoteWanted = List(locations).Any(IsRemote);
        _exclude = WordsPattern(List(exclude));
    }

    /// <summary>
    /// A job matches when its role or description has one of the keywords, its location has one of the places
    /// (or it's remote and "remote" is one of them), and its role has none of the words to exclude,
    /// and it's done where the user chose (on-site, hybrid, remote).
    /// Settings left empty let every job through.
    /// </summary>
    public bool Matches(FoundJob job) => MatchesWorkplace(job) && MatchesOtherwise(job);

    /// <summary>Left out only because the posting doesn't say where the work is done; the page says how many.</summary>
    public bool LeftOutAsNotStated(FoundJob job) =>
        _workplace is not ("" or NotStated) && job.Workplace is null && MatchesOtherwise(job);

    /// <summary>The workplace choice for jobs whose posting doesn't say.</summary>
    public const string NotStated = "notStated";

    /// <summary>One of "onSite", "hybrid", "remote", "notStated", or empty (all) for anything else.</summary>
    public static string WorkplaceChoice(string? choice) =>
        new[] { "onSite", "hybrid", "remote", NotStated }.FirstOrDefault(c => c.Equals(choice?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";

    private bool MatchesWorkplace(FoundJob job) =>
        _workplace == "" || (job.Workplace is { } w ? w.ToString().Equals(_workplace, StringComparison.OrdinalIgnoreCase) : _workplace == NotStated);

    private bool MatchesOtherwise(FoundJob job)
    {
        if (_exclude is not null && _exclude.IsMatch(job.Role)) return false;
        if (_keywords is not null && !_keywords.IsMatch(job.Role) && !_keywords.IsMatch(job.Description ?? "")) return false;
        if (_locations.Length == 0 && !_remoteWanted) return true;
        var location = job.Location ?? "";
        return _locations.Any(l => location.Contains(l, StringComparison.OrdinalIgnoreCase))
            || (_remoteWanted && (job.Workplace == Workplace.Remote || IsRemote(location)));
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

/// <summary>
/// The jobs already in the list, to keep them out of the inbox: by link, by the board's job id in the link, and by
/// company and role. The same job often has several links (the company's site, the board, the application form).
/// </summary>
public sealed partial class TrackedJobs
{
    private readonly Dictionary<string, TrackedJob> _byUrl = [];
    private readonly Dictionary<string, TrackedJob> _byJobId = [];
    private readonly Dictionary<string, List<(string Company, TrackedJob Job)>> _byNumber = [];
    private readonly Dictionary<string, TrackedJob> _byName = [];

    public TrackedJobs(IEnumerable<Job> jobs)
    {
        foreach (var job in jobs)
        {
            var entry = new TrackedJob(job.Id, job.Status);
            _byName.TryAdd(NameKey(job.Company, job.Role), entry);
            if (UrlKey(job.Url) is not { } url) continue;
            _byUrl.TryAdd(url, entry);
            foreach (Match m in BoardJobId().Matches(url)) _byJobId.TryAdd(m.Value, entry);
            foreach (Match m in LongNumber().Matches(url))
            {
                if (!_byNumber.TryGetValue(m.Value, out var same)) _byNumber[m.Value] = same = [];
                same.Add((CompanyKey(job.Company), entry));
            }
        }
    }

    /// <summary>The tracked job that is this found job, or null. externalId is the job's id on its board.</summary>
    public TrackedJob? Find(string company, string role, string? url, string? externalId = null)
    {
        if (UrlKey(url) is { } u && _byUrl.TryGetValue(u, out var byUrl)) return byUrl;
        if (externalId?.ToLowerInvariant() is { } id)
        {
            if (_byJobId.TryGetValue(id, out var byId)) return byId;
            // Any site can have a number like this in its links, so the company must be the same too.
            if (_byNumber.TryGetValue(id, out var same))
            {
                var key = CompanyKey(company);
                foreach (var (other, job) in same)
                    if (SameCompany(key, other)) return job;
            }
        }
        return _byName.GetValueOrDefault(NameKey(company, role));
    }

    private static string? UrlKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var key = url.Trim().ToLowerInvariant();
        key = key.StartsWith("https://") ? key[8..] : key.StartsWith("http://") ? key[7..] : key;
        if (key.StartsWith("www.")) key = key[4..];
        return key.TrimEnd('/');
    }

    private static string NameKey(string company, string role) =>
        CompanyKey(company) + "|" + Spaces().Replace(role.Trim().ToLowerInvariant(), " ");

    /// <summary>"Acme, Inc." and "Acme (Globex)" -> "acme".</summary>
    private static string CompanyKey(string company)
    {
        var name = company.ToLowerInvariant();
        var plain = NotLetters().Replace(InBrackets().Replace(name, " "), " ").Trim();
        plain = LegalForm().Replace(plain, "");
        return plain.Length > 0 ? plain : name.Trim();
    }

    /// <summary>The same name, or one is the start of the other ("acme" and "acme networks").</summary>
    private static bool SameCompany(string a, string b) =>
        a == b || (a.Length > 0 && b.StartsWith(a + " ")) || (b.Length > 0 && a.StartsWith(b + " "));

    // Ids that name one job wherever they appear: Greenhouse's link parameters, and the long ids of Lever and Ashby.
    [GeneratedRegex(@"(?<=[?&](?:gh_jid|token)=)\d+|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}")]
    private static partial Regex BoardJobId();

    // Also Comeet's short ids: acme.example/careers?jobid=12.34a.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])\d{7,}(?!\d)|(?<=[/=])[0-9a-f]{2}\.[0-9a-f]{3}(?![\p{L}\p{N}.])")]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex InBrackets();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotLetters();

    [GeneratedRegex(@"(?: (?:inc|ltd|llc|limited|gmbh|corp|corporation|plc))+$")]
    private static partial Regex LegalForm();
}
