using System.Text.RegularExpressions;
using JobTracker.Api.Hosting;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>Which board a company's jobs are on, and its id there.</summary>
public record BoardRef(JobBoardKind Board, string Slug);

/// <summary>Finds the job board behind what the user pastes. Replaced by a stand-in in the tests.</summary>
public interface IBoardDetector
{
    Task<BoardRef> DetectAsync(string input, CancellationToken ct);
}

/// <summary>
/// Turns a job-board link (boards.greenhouse.io/acme, jobs.lever.co/acme, ...) or a company's own careers page into
/// the board and the company's id there. A careers page is downloaded once and searched for links to a board or
/// the board's embed code.
/// </summary>
public partial class BoardDetector(HttpClient http) : IBoardDetector
{
    public const string Unsupported =
        "This careers page doesn't use a job board Job Tracker can read. It reads Greenhouse, Lever, Ashby, SmartRecruiters, Eightfold and Comeet. "
        + "Open one of the company's jobs: if its link names one of those, paste that link instead.";

    // Careers pages are small; a page larger than this isn't searched further.
    private const int MaxPageBytes = 3 * 1024 * 1024;

    public async Task<BoardRef> DetectAsync(string input, CancellationToken ct)
    {
        var text = input.Trim();
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.Host.Contains('.'))
            throw new BoardException("Paste the link to the company's careers page or job board, such as https://jobs.lever.co/acme.");

        if (FromLink(uri) is { } direct) return direct;

        string html;
        Uri final;
        try { (html, final) = await GetPageAsync(uri, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new BoardException($"Couldn't open {uri.Host} ({e.Message}).");
        }
        // A careers page that redirects to the board (careers.acme.com -> jobs.lever.co/acme) is found by its address.
        var found = FromLink(final) ?? FromPage(html);
        if (found is null && EightfoldSite.FromPage(final, html) is { } site) found = new(JobBoardKind.Eightfold, site.Slug);
        // The pasted link's location counts, also when it led to the board through another page.
        if (found is { Board: JobBoardKind.Eightfold } && EightfoldSite.LocationIn(uri) is { } location
            && EightfoldSite.FromSlug(found.Slug) is { Location: null } everywhere)
            found = found with { Slug = (everywhere with { Location = location.Trim() }).Slug };
        return found ?? throw new BoardException(Unsupported);
    }

    /// <summary>The board, when the link itself is a job-board link (or a job on one).</summary>
    public static BoardRef? FromLink(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? first = segments.Length > 0 ? Uri.UnescapeDataString(segments[0]) : null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

        BoardRef? Make(JobBoardKind board, string? slug) =>
            slug is not null && JobBoardReader.IsValidSlug(slug) ? new BoardRef(board, slug) : null;

        switch (host)
        {
            case "boards.greenhouse.io" or "job-boards.greenhouse.io" or "job-boards.eu.greenhouse.io" or "boards.eu.greenhouse.io":
                // The embed form: boards.greenhouse.io/embed/job_board?for=acme
                if (first is "embed") return Make(JobBoardKind.Greenhouse, query["for"]);
                return Make(JobBoardKind.Greenhouse, first);
            case "boards-api.greenhouse.io":
                // boards-api.greenhouse.io/v1/boards/acme/jobs
                return segments is [_, "boards", var gh, ..] ? Make(JobBoardKind.Greenhouse, gh) : null;
            case "jobs.lever.co":
                return Make(JobBoardKind.Lever, first);
            case "api.lever.co":
                return segments is [_, "postings", var lv, ..] ? Make(JobBoardKind.Lever, lv) : null;
            case "jobs.ashbyhq.com":
                return Make(JobBoardKind.Ashby, first);
            case "api.ashbyhq.com":
                return segments is ["posting-api", "job-board", var ab, ..] ? Make(JobBoardKind.Ashby, ab) : null;
            case "jobs.smartrecruiters.com" or "careers.smartrecruiters.com":
                return Make(JobBoardKind.SmartRecruiters, first);
            case "api.smartrecruiters.com":
                return segments is [_, "companies", var sr, ..] ? Make(JobBoardKind.SmartRecruiters, sr) : null;
            default:
                // Greenhouse's embed script, written in the page as a link: ...greenhouse.io/embed/job_board/js?for=acme
                if (host.EndsWith(".greenhouse.io") && query["for"] is { } forSlug) return Make(JobBoardKind.Greenhouse, forSlug);
                if (ComeetPage.FromLink(uri) is { } comeet) return new(JobBoardKind.Comeet, comeet.Slug);
                return EightfoldSite.FromLink(uri) is { } site ? new(JobBoardKind.Eightfold, site.Slug) : null;
        }
    }

    /// <summary>The first job-board link in a careers page's HTML, or null when it has none.</summary>
    public static BoardRef? FromPage(string html)
    {
        // Links in scripts are often written with escaped slashes (https:\/\/jobs.lever.co\/acme).
        var page = html.Replace("\\/", "/").Replace("&amp;", "&");
        foreach (Match m in BoardLink().Matches(page))
        {
            if (Uri.TryCreate(m.Value, UriKind.Absolute, out var uri) && FromLink(uri) is { } found)
                return found;
        }
        return null;
    }

    private async Task<(string Html, Uri Final)> GetPageAsync(Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd($"Mozilla/5.0 (compatible; JobTracker/{AppInfo.Version})");
        request.Headers.Accept.ParseAdd("text/html");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var final = response.RequestMessage?.RequestUri ?? uri;
        if (FromLink(final) is not null) return ("", final);
        if (!response.IsSuccessStatusCode)
            throw new BoardException($"{uri.Host} answered {(int)response.StatusCode}. Check the link, or paste the link of one of its jobs.");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxPageBytes];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), ct)) > 0)
            total += read;
        return (System.Text.Encoding.UTF8.GetString(buffer, 0, total), final);
    }

    // Links to the boards: their own hosts, with a path or the embed query.
    [GeneratedRegex(@"https?://(?:[a-z0-9-]+\.)*(?:greenhouse\.io|lever\.co|ashbyhq\.com|smartrecruiters\.com|comeet\.com?|jobs\.nvidia\.com|apply\.careers\.microsoft\.com)[^\s""'<>)\\]*", RegexOptions.IgnoreCase)]
    private static partial Regex BoardLink();
}
