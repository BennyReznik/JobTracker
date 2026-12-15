using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>
/// A company's careers site on Eightfold, which large companies such as Microsoft and NVIDIA run under their own address.
/// Location: only the jobs there (their search's "location"), or null for everywhere. Kept as one text in
/// WatchedCompany.Slug: "jobs.acme.com/acme.com/Israel".
/// </summary>
public partial record EightfoldSite(string Host, string Domain, string? Location)
{
    /// <summary>
    /// These sites give 10 jobs at a time and refuse a program that asks often, so without a location only the newest
    /// are read: thousands of jobs would take hundreds of requests at every check.
    /// </summary>
    public const int MostJobs = 500;

    // Careers sites known to be on Eightfold, for links to them in the company's other pages. Others are recognised by their page.
    private static readonly Dictionary<string, string> Known = new()
    {
        ["jobs.nvidia.com"] = "nvidia.com",
        ["nvidia.eightfold.ai"] = "nvidia.com",
        ["apply.careers.microsoft.com"] = "microsoft.com",
        ["jobs.careers.microsoft.com"] = "microsoft.com",
    };

    public string Slug => $"{Host}/{Domain}/{Uri.EscapeDataString(Location ?? "")}";

    public static EightfoldSite? FromSlug(string slug) =>
        slug.Split('/') is [var host, var domain, var location] ? Make(host, domain, Uri.UnescapeDataString(location)) : null;

    /// <summary>The site, when the link is to one of the known ones.</summary>
    public static EightfoldSite? FromLink(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        return Known.TryGetValue(host, out var domain)
            ? Make(host.StartsWith("jobs.careers.microsoft") ? "apply.careers.microsoft.com" : host, domain, LocationIn(uri)) : null;
    }

    /// <summary>The site, when the page at this address is an Eightfold careers page.</summary>
    public static EightfoldSite? FromPage(Uri uri, string html) =>
        html.Contains("app.eightfold.ai", StringComparison.OrdinalIgnoreCase)
        && PageDomain().Match(WebUtility.HtmlDecode(html)) is { Success: true } m
            ? Make(uri.Host.ToLowerInvariant(), m.Groups[1].Value.ToLowerInvariant(), LocationIn(uri)) : null;

    /// <summary>The location searched for in a careers link: jobs.acme.com/careers?location=Israel.</summary>
    public static string? LocationIn(Uri uri) => System.Web.HttpUtility.ParseQueryString(uri.Query)["location"];

    private static EightfoldSite? Make(string host, string domain, string? location)
    {
        location = string.IsNullOrWhiteSpace(location) ? null : location.Trim();
        return HostName().IsMatch(host) && HostName().IsMatch(domain) && location is not { Length: > 60 } ? new(host, domain, location) : null;
    }

    // By time: in their usual order a job can be on two pages, and another on none.
    public string ListUrl(int start) =>
        $"https://{Host}/api/pcsx/search?domain={Domain}&query=&location={Uri.EscapeDataString(Location ?? "")}&sort_by=timestamp&start={start}";

    public string JobUrl(string id) => $"https://{Host}/api/pcsx/position_details?position_id={Uri.EscapeDataString(id)}&domain={Domain}&hl=en";

    /// <summary>"acme.com" -> "Acme", as the list doesn't give the company's name.</summary>
    public string CompanyName => JobWatcher.NameFromSlug(Domain.Split('.')[^2]);

    public BoardRead Parse(string json, out int total)
    {
        using var doc = JsonDocument.Parse(json);
        total = 0;
        var jobs = new List<BoardJob>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return new(CompanyName, jobs);
        if (data.TryGetProperty("count", out var count) && count.TryGetInt32(out var n)) total = n;
        if (!data.TryGetProperty("positions", out var positions) || positions.ValueKind != JsonValueKind.Array) return new(CompanyName, jobs);
        foreach (var p in positions.EnumerateArray())
        {
            if (!p.TryGetProperty("id", out var idEl)) continue;
            var id = idEl.ToString();
            var places = p.TryGetProperty("locations", out var l) && l.ValueKind == JsonValueKind.Array
                ? string.Join("; ", l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())) : "";
            Workplace? workplace = Str(p, "workLocationOption") switch
            {
                "onsite" => Workplace.OnSite,
                "hybrid" => Workplace.Hybrid,
                { } r when r.StartsWith("remote") => Workplace.Remote,   // also "remote_local"
                _ => null,
            };
            DateTime? posted = p.TryGetProperty("postedTs", out var ts) && ts.ValueKind == JsonValueKind.Number && ts.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
            jobs.Add(new(id, Str(p, "name")?.Trim() ?? "", places.Length > 0 ? places : null, workplace,
                $"https://{Host}/careers/job/{Uri.EscapeDataString(id)}", posted, null));
        }
        return new(CompanyName, jobs);
    }

    public static string? ParseJob(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? Text.FromHtml(Str(data, "jobDescription")) : null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"^(?=.{4,100}$)(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}$")]
    private static partial Regex HostName();

    [GeneratedRegex(@"\{\s*""domain"":\s*""([A-Za-z0-9.-]+)"",\s*""configs""")]
    private static partial Regex PageDomain();
}
