using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobTracker.Api.Hosting;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>One job as a board lists it. Workplace only when the board has a field for it. Description is plain text (or null when the board's list has none).</summary>
public record BoardJob(string ExternalId, string Role, string? Location, Workplace? Workplace, string Url, DateTime? PostedUtc, string? Description);

/// <summary>A board's answer: the company's name if the board gives it, and its open jobs.</summary>
public record BoardRead(string? CompanyName, IReadOnlyList<BoardJob> Jobs);

/// <summary>Why a board couldn't be read, in words for the page.</summary>
public class BoardException(string message) : Exception(message);

/// <summary>Reads a company's open jobs from its board. Replaced by a stand-in in the tests.</summary>
public interface IJobBoardReader
{
    Task<BoardRead> ReadAsync(JobBoardKind board, string slug, CancellationToken ct);

    /// <summary>One job's description: for a board whose list has none (SmartRecruiters, Eightfold), or the link of a tracked job.</summary>
    Task<string?> DescribeAsync(JobBoardKind board, string slug, string externalId, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>
/// The public job lists of the hiring systems many companies use for their careers page. They need no key and
/// nothing about you is sent: only the company's id on that board. Each Parse function reads the board's answer,
/// so the tests can use saved answers without the internet.
/// </summary>
public class JobBoardReader(HttpClient http) : IJobBoardReader
{
    /// <summary>A company's id on a board: letters, digits, dots, dashes and underscores.</summary>
    public static bool IsValidSlug(string slug) => Regex.IsMatch(slug, "^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$");

    /// <summary>The name to show for a board.</summary>
    public static string Label(JobBoardKind board) => board switch
    {
        JobBoardKind.SmartRecruiters => "SmartRecruiters",
        _ => board.ToString(),
    };

    // SmartRecruiters lists 100 jobs a page and a very large company has thousands. The limit only stops a list that never ends.
    private const int SmartRecruitersPages = 200;

    /// <summary>How to wait between requests; the tests don't.</summary>
    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    public async Task<BoardRead> ReadAsync(JobBoardKind board, string slug, CancellationToken ct)
    {
        if (board == JobBoardKind.Eightfold) return await ReadEightfoldAsync(slug, ct);
        if (board == JobBoardKind.Comeet)
        {
            var page = ComeetPage.FromSlug(slug) ?? throw new BoardException($"\"{slug}\" isn't a careers page on Comeet.");
            return ComeetPage.Parse(await GetAsync(board, page.Url, ct, accept: "text/html"));
        }
        if (!IsValidSlug(slug)) throw new BoardException($"\"{slug}\" isn't a company id on {Label(board)}.");
        var s = Uri.EscapeDataString(slug);
        switch (board)
        {
            case JobBoardKind.Greenhouse:
                return ParseGreenhouse(await GetAsync(board, $"https://boards-api.greenhouse.io/v1/boards/{s}/jobs?content=true", ct));
            case JobBoardKind.Lever:
                return ParseLever(await GetAsync(board, $"https://api.lever.co/v0/postings/{s}?mode=json", ct));
            case JobBoardKind.Ashby:
                return ParseAshby(await GetAsync(board, $"https://api.ashbyhq.com/posting-api/job-board/{s}", ct));
            case JobBoardKind.SmartRecruiters:
                var jobs = new List<BoardJob>();
                string? name = null;
                for (var page = 0; page < SmartRecruitersPages; page++)
                {
                    var read = ParseSmartRecruiters(
                        await GetAsync(board, $"https://api.smartrecruiters.com/v1/companies/{s}/postings?limit=100&offset={page * 100}", ct), slug, out var total);
                    name ??= read.CompanyName;
                    jobs.AddRange(read.Jobs);
                    if (read.Jobs.Count == 0 || jobs.Count >= total) break;
                }
                // SmartRecruiters answers an unknown company with an empty list, not "not found".
                return new BoardRead(name, jobs);
            default:
                throw new BoardException("Job Tracker can't read that board.");
        }
    }

    private async Task<BoardRead> ReadEightfoldAsync(string slug, CancellationToken ct)
    {
        var site = EightfoldSite.FromSlug(slug) ?? throw new BoardException($"\"{slug}\" isn't a careers site on Eightfold.");
        var jobs = new List<BoardJob>();
        while (true)
        {
            var read = site.Parse(await GetAsync(JobBoardKind.Eightfold, site.ListUrl(jobs.Count), ct, waits: [5, 10, 20, 30, 60]), out var total);
            jobs.AddRange(read.Jobs);
            if (read.Jobs.Count == 0 || jobs.Count >= total || (site.Location is null && jobs.Count >= EightfoldSite.MostJobs)) break;
            await Wait(TimeSpan.FromSeconds(1), ct);
        }
        return new(site.CompanyName, jobs);
    }

    public async Task<string?> DescribeAsync(JobBoardKind board, string slug, string externalId, CancellationToken ct)
    {
        if (board == JobBoardKind.Eightfold)
            return EightfoldSite.FromSlug(slug) is { } site
                ? EightfoldSite.ParseJob(await GetAsync(board, site.JobUrl(externalId), ct, waits: [2, 5])) : null;
        if (!IsValidSlug(slug)) return null;
        var (s, id) = (Uri.EscapeDataString(slug), Uri.EscapeDataString(externalId));
        return board switch
        {
            JobBoardKind.Greenhouse => ParseGreenhouseJob(await GetAsync(board, $"https://boards-api.greenhouse.io/v1/boards/{s}/jobs/{id}", ct)),
            JobBoardKind.Lever => ParseLeverJob(await GetAsync(board, $"https://api.lever.co/v0/postings/{s}/{id}", ct)),
            JobBoardKind.SmartRecruiters => ParseSmartRecruitersJob(await GetAsync(board, $"https://api.smartrecruiters.com/v1/companies/{s}/postings/{id}", ct)),
            // Ashby has no address for one job.
            JobBoardKind.Ashby => (await ReadAsync(board, slug, ct)).Jobs.FirstOrDefault(j => j.ExternalId == externalId)?.Description,
            _ => null,
        };
    }

    /// <summary>waits: how many seconds to wait, each time the site says it's asked too often, before asking again.</summary>
    private async Task<string> GetAsync(JobBoardKind board, string url, CancellationToken ct, int[]? waits = null, int tried = 0, string accept = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"JobTracker/{AppInfo.Version}");
        request.Headers.Accept.ParseAdd(accept);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new BoardException($"{Label(board)} didn't answer ({e.Message}). Job Tracker tries again at the next check.");
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new BoardException($"{Label(board)} has no job board with that company id. It may have moved to another system.");
            if (response.StatusCode == HttpStatusCode.TooManyRequests && tried < waits?.Length)
            {
                var asked = response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
                var wait = TimeSpan.FromSeconds(Math.Clamp(asked.TotalSeconds, waits[tried], 120));
                await Wait(wait, ct);
                return await GetAsync(board, url, ct, waits, tried + 1, accept);
            }
            if (!response.IsSuccessStatusCode)
                throw new BoardException($"{Label(board)} answered {(int)response.StatusCode}. Job Tracker tries again at the next check.");
            return await response.Content.ReadAsStringAsync(ct);
        }
    }

    public static BoardRead ParseGreenhouse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var jobs = new List<BoardJob>();
        string? company = null;
        foreach (var j in Array(doc.RootElement, "jobs"))
        {
            company ??= Str(j, "company_name");
            var id = j.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
            var url = Str(j, "absolute_url");
            if (id is null || url is null) continue;
            var location = j.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object ? Str(loc, "name") : null;
            var content = GreenhouseDescription(j);
            jobs.Add(new(id, Str(j, "title") ?? "", location, null, url,
                Date(Str(j, "first_published") ?? Str(j, "updated_at")), content));
        }
        return new(company, jobs);
    }

    public static string? ParseGreenhouseJob(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return GreenhouseDescription(doc.RootElement);
    }

    /// <summary>The description is HTML, escaped once more ("&amp;lt;p&amp;gt;").</summary>
    private static string? GreenhouseDescription(JsonElement job) =>
        Str(job, "content") is { } c ? Text.FromHtml(WebUtility.HtmlDecode(c)) : null;

    public static BoardRead ParseLever(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var jobs = new List<BoardJob>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return new(null, jobs);
        foreach (var j in doc.RootElement.EnumerateArray())
        {
            var id = Str(j, "id");
            var url = Str(j, "hostedUrl");
            if (id is null || url is null) continue;
            var location = j.TryGetProperty("categories", out var cat) && cat.ValueKind == JsonValueKind.Object ? Str(cat, "location") : null;
            var workplace = WorkplaceType(j);
            DateTime? posted = j.TryGetProperty("createdAt", out var created) && created.TryGetInt64(out var ms)
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null;
            jobs.Add(new(id, Str(j, "text") ?? "", location, workplace, url, posted, LeverDescription(j)));
        }
        return new(null, jobs);
    }

    public static string? ParseLeverJob(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return LeverDescription(doc.RootElement);
    }

    /// <summary>Lever keeps the introduction, the lists (such as the requirements) and the closing part apart.</summary>
    private static string? LeverDescription(JsonElement job) => Text.Clean(string.Join("\n\n",
        Array(job, "lists").Select(l => $"{Str(l, "text")}\n{Text.FromHtml(Str(l, "content"))}")
            .Prepend(Str(job, "descriptionPlain")).Append(Str(job, "additionalPlain"))));

    public static BoardRead ParseAshby(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var jobs = new List<BoardJob>();
        foreach (var j in Array(doc.RootElement, "jobs"))
        {
            if (j.TryGetProperty("isListed", out var listed) && listed.ValueKind == JsonValueKind.False) continue;
            var id = Str(j, "id");
            var url = Str(j, "jobUrl");
            if (id is null || url is null) continue;
            var location = Str(j, "location");
            // Companies also set isRemote on hybrid jobs, so it only counts without a workplace type.
            var workplace = WorkplaceType(j) ?? (True(j, "isRemote") ? Workplace.Remote : null);
            jobs.Add(new(id, (Str(j, "title") ?? "").Trim(), location, workplace, url, Date(Str(j, "publishedAt")), Text.Clean(Str(j, "descriptionPlain"))));
        }
        return new(null, jobs);
    }

    public static BoardRead ParseSmartRecruiters(string json, string slug, out int total)
    {
        using var doc = JsonDocument.Parse(json);
        total = doc.RootElement.TryGetProperty("totalFound", out var t) && t.TryGetInt32(out var n) ? n : 0;
        var jobs = new List<BoardJob>();
        string? company = null;
        foreach (var j in Array(doc.RootElement, "content"))
        {
            var id = Str(j, "id");
            if (id is null) continue;
            if (j.TryGetProperty("company", out var c) && c.ValueKind == JsonValueKind.Object) company ??= Str(c, "name");
            string? location = null;
            Workplace? workplace = null;
            if (j.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object)
            {
                location = Str(loc, "fullLocation") ?? string.Join(", ", new[] { Str(loc, "city"), Str(loc, "country") }.Where(x => x is not null));
                workplace = True(loc, "remote") ? Workplace.Remote : True(loc, "hybrid") ? Workplace.Hybrid
                    : loc.TryGetProperty("hybrid", out _) ? Workplace.OnSite : null;
            }
            jobs.Add(new(id, Str(j, "name") ?? "", location, workplace,
                $"https://jobs.smartrecruiters.com/{Uri.EscapeDataString(slug)}/{Uri.EscapeDataString(id)}", Date(Str(j, "releasedDate")), null));
        }
        return new(company, jobs);
    }

    /// <summary>One SmartRecruiters job: the parts of its ad, each under its title.</summary>
    public static string? ParseSmartRecruitersJob(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("jobAd", out var ad) || ad.ValueKind != JsonValueKind.Object
            || !ad.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Object) return null;
        return Text.Clean(string.Join("\n\n", new[] { "jobDescription", "qualifications", "additionalInformation", "companyDescription" }
            .Where(n => sections.TryGetProperty(n, out var s) && s.ValueKind == JsonValueKind.Object && Str(s, "text") is not null)
            .Select(n => sections.GetProperty(n))
            .Select(s => $"{Str(s, "title")}\n{Text.FromHtml(Str(s, "text"))}")));
    }

    private static IEnumerable<JsonElement> Array(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray() : [];

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static DateTime? Date(string? s) =>
        DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d.UtcDateTime : null;

    private static bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Lever's and Ashby's field: "onsite"/"OnSite", "hybrid", "remote"; also "unspecified".</summary>
    private static Workplace? WorkplaceType(JsonElement job) => Str(job, "workplaceType")?.ToLowerInvariant() switch
    {
        "onsite" or "on-site" => Workplace.OnSite,
        "hybrid" => Workplace.Hybrid,
        "remote" => Workplace.Remote,
        _ => null,
    };
}

/// <summary>Plain text from job descriptions.</summary>
public static partial class Text
{
    /// <summary>The text of an HTML description: paragraphs and list items on their own lines, no tags.</summary>
    public static string? FromHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var text = BlockEnd().Replace(html, "\n");
        text = Tag().Replace(text, "");
        return Clean(WebUtility.HtmlDecode(text));
    }

    /// <summary>Trimmed lines, no runs of blank lines or spaces; null when empty.</summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Replace("\r", "").Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        var joined = BlankLines().Replace(string.Join("\n", lines), "\n\n").Trim();
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>The first part of a text, cut at a word, with "…" when it was cut.</summary>
    public static string? Snippet(string? text, int max = 600)
    {
        if (text is null || text.Length <= max) return text;
        var cut = text.LastIndexOf(' ', max);
        return text[..(cut > max / 2 ? cut : max)].TrimEnd() + "…";
    }

    [GeneratedRegex(@"<\s*(br|/p|/li|/h[1-6]|/div|/tr)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t ]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
