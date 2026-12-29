using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>
/// A company's public careers page on Comeet, the hiring system of many Israeli companies:
/// www.comeet.com/jobs/acme/12.34A. The page holds all the open jobs as data, with their descriptions, so one page
/// is read and no key is needed. Kept as one text in WatchedCompany.Slug: "acme/12.34A".
/// </summary>
public partial record ComeetPage(string Company, string Uid)
{
    public string Slug => $"{Company}/{Uid}";

    public string Url => $"https://www.comeet.com/jobs/{Uri.EscapeDataString(Company)}/{Uid}";

    public static ComeetPage? FromSlug(string slug) => slug.Split('/') is [var company, var uid] ? Make(company, uid) : null;

    /// <summary>The company's page, when the link is to it or to one of its jobs (www.comeet.com/jobs/acme/12.34A/engineer/56.789).</summary>
    public static ComeetPage? FromLink(Uri uri) =>
        uri.Host.ToLowerInvariant() is "www.comeet.com" or "comeet.com" or "www.comeet.co" or "comeet.co"
        && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is ["jobs", var company, var uid, ..]
            ? Make(Uri.UnescapeDataString(company), uid) : null;

    // Both parts are written the same way each time, so a company isn't watched twice.
    private static ComeetPage? Make(string company, string uid) =>
        JobBoardReader.IsValidSlug(company) && CompanyUid().IsMatch(uid) ? new(company.ToLowerInvariant(), uid.ToUpperInvariant()) : null;

    /// <summary>The company's name and jobs in its page. Comeet sends the link of an unknown company to its home page, which has none.</summary>
    public static BoardRead Parse(string html)
    {
        using var positions = Data(html, Positions());
        if (positions?.RootElement.ValueKind != JsonValueKind.Array)
            throw new BoardException("Comeet has no careers page at that link. The company may have moved to another system.");
        using var company = Data(html, CompanyData());

        var jobs = new List<BoardJob>();
        foreach (var j in positions.RootElement.EnumerateArray())
        {
            var id = Str(j, "uid");
            // The page on Comeet: the company's own link is often to its list of jobs.
            var url = Str(j, "url_comeet_hosted_page") ?? Str(j, "url_active_page");
            if (id is null || url is null || (j.TryGetProperty("is_internal", out var i) && i.ValueKind == JsonValueKind.True)) continue;
            // No posted date: Comeet only says when the job was last changed.
            jobs.Add(new(id, (Str(j, "name") ?? "").Trim(), Location(j), WorkplaceOf(j), url, null, Description(j)));
        }
        return new(company is null ? null : Str(company.RootElement, "name"), jobs);
    }

    /// <summary>The text of a job in Comeet's data: its parts, such as the requirements, each under its title.</summary>
    public static string? Description(JsonElement job)
    {
        if (job.ValueKind != JsonValueKind.Object || !job.TryGetProperty("custom_fields", out var fields) || fields.ValueKind != JsonValueKind.Object
            || !fields.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array) return null;
        return Text.Clean(string.Join("\n\n", details.EnumerateArray()
            .Select(d => (Name: Str(d, "name"), Text: Text.FromHtml(Str(d, "value"))))
            .Where(d => d.Text is not null)
            .Select(d => $"{d.Name}\n{d.Text}")));
    }

    /// <summary>The value written in the page's script where the pattern ends, or null when there's none.</summary>
    public static JsonDocument? Data(string html, Regex before)
    {
        if (before.Match(html) is not { Success: true } m) return null;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(html[(m.Index + m.Length)..]));
            return JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException) { return null; }
    }

    // is_remote is also set on hybrid jobs, so it only counts without a workplace type.
    private static Workplace? WorkplaceOf(JsonElement job) => Str(job, "workplace_type")?.ToLowerInvariant() switch
    {
        "on-site" or "onsite" => Workplace.OnSite,
        "hybrid" => Workplace.Hybrid,
        "remote" => Workplace.Remote,
        _ => job.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object
            && l.TryGetProperty("is_remote", out var r) && r.ValueKind == JsonValueKind.True ? Workplace.Remote : null,
    };

    /// <summary>
    /// The company's name for the place ("Tel Aviv", or only "Office"), the city and the country, without saying
    /// anything twice, so a filter on a city or a country finds the job.
    /// </summary>
    private static string? Location(JsonElement job)
    {
        if (!job.TryGetProperty("location", out var l) || l.ValueKind != JsonValueKind.Object) return null;
        var (name, city, country) = (Str(l, "name")?.Trim(), Str(l, "city")?.Trim(), Country(Str(l, "country")));
        var parts = new List<string>();
        if (name is not null && !(city is not null && Same(city, name.Split(',')[0]))) parts.Add(name);
        if (city is not null && !parts.Any(p => Same(p, city))) parts.Add(city);
        if (country is not null && !parts.Any(p => Same(p, country))) parts.Add(country);
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>One place's letters are in the other: "Tel-Aviv" in "Tel Aviv-Yafo".</summary>
    private static bool Same(string text, string part) =>
        NotLetters().Replace(part, "") is { Length: > 0 } p && NotLetters().Replace(text, "").Contains(p, StringComparison.OrdinalIgnoreCase);

    /// <summary>"IL" -> "Israel".</summary>
    private static string? Country(string? code)
    {
        if (code is null) return null;
        try { return new RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        && v.GetString() is { Length: > 0 } s ? s : null;

    [GeneratedRegex(@"^[0-9A-F]{2}\.[0-9A-F]{3}$", RegexOptions.IgnoreCase)]
    private static partial Regex CompanyUid();

    [GeneratedRegex(@"(?<![A-Za-z_])COMPANY_POSITIONS_DATA\s*=\s*(?=[\[{])")]
    private static partial Regex Positions();

    [GeneratedRegex(@"(?<![A-Za-z_])COMPANY_DATA\s*=\s*(?=\{)")]
    private static partial Regex CompanyData();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotLetters();
}
