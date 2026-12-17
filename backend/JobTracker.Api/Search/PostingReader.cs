using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobTracker.Api.Hosting;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>Reads the posting behind a job's link. Replaced by a stand-in in the tests.</summary>
public interface IPostingReader
{
    /// <summary>The posting's text, or null when the link doesn't give one (closed, needs a login, blocks programs).</summary>
    Task<string?> ReadAsync(string url, string role, CancellationToken ct);
}

/// <summary>
/// Reads one posting: from the job board's public list when the link is to a board, otherwise from the page itself.
/// A wrong text would give a wrong percentage, so a page only counts when it clearly is that job: many sites send
/// the link of a closed job to their list of jobs.
/// </summary>
public sealed partial class PostingReader(HttpClient http, IJobBoardReader boards, ILogger<PostingReader> log) : IPostingReader
{
    private const int MaxPageBytes = 3 * 1024 * 1024;
    /// <summary>Shorter than this is a teaser or a "job closed" message.</summary>
    private const int ShortestPosting = 600;
    /// <summary>Longer than this is more than one job, or a page's inner data.</summary>
    private const int LongestPage = 25_000;

    public async Task<string?> ReadAsync(string url, string role, CancellationToken ct)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        try
        {
            if (JobOnBoard(uri) is { } job && await DescribeAsync(job.Board, job.Id, ct) is { } described) return described;
            if (BambooHrData(uri) is { } data)
                return await GetPageAsync(data, ct) is { } json ? FromBambooHr(json) : null;
            return await GetPageAsync(uri, ct) is { } html ? FromPage(html, role) : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogInformation("Couldn't read a posting at {Host}: {Error}", uri.Host, e.Message);
            return null;
        }
    }

    private async Task<string?> DescribeAsync(BoardRef board, string id, CancellationToken ct)
    {
        try { return await boards.DescribeAsync(board.Board, board.Slug, id, ct); }
        catch (Exception e) when (e is BoardException or JsonException) { return null; }   // Closed, or moved: the page may still say.
    }

    /// <summary>The board and the job's id there, when the link is to one job on a board Job Tracker can read.</summary>
    public static (BoardRef Board, string Id)? JobOnBoard(Uri uri)
    {
        if (BoardDetector.FromLink(uri) is not { } board) return null;
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var id = board.Board switch
        {
            JobBoardKind.Greenhouse => path is [_, "jobs", var gh, ..] ? gh : query["token"] ?? query["gh_jid"],
            JobBoardKind.Lever or JobBoardKind.Ashby => path is [_, var l, ..] ? l : null,
            // The id, then often the title: "744000012345678-backend-engineer".
            JobBoardKind.SmartRecruiters => path is [_, var sr, ..] ? sr.Split('-')[0] : null,
            JobBoardKind.Eightfold => path is ["careers", "job", var e, ..] ? e.Split('-')[0] : query["pid"],
            _ => null,
        };
        return id is not null && JobBoardReader.IsValidSlug(id) ? (board, id) : null;
    }

    /// <summary>The posting in a page: its data for search engines, Comeet's data, or the page's own text.</summary>
    public static string? FromPage(string html, string role)
    {
        var data = FromSearchData(html);
        // Some sites put only the start there, "about us".
        if (data?.Length >= ShortestPosting && AsksFor().IsMatch(data)) return data;
        if (FromComeet(html) is { } comeet) return comeet;
        return FromText(html, role) ?? (data?.Length >= ShortestPosting / 3 ? data : null);
    }

    /// <summary>Many careers pages describe the job for search engines (schema.org JobPosting).</summary>
    private static string? FromSearchData(string html)
    {
        foreach (Match m in SearchData().Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(m.Groups[1].Value, new JsonDocumentOptions { AllowTrailingCommas = true });
                if (Posting(doc.RootElement) is { } posting && posting.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String)
                    // Some sites escape the HTML once more ("&lt;p&gt;").
                    return d.GetString() is { } text ? Text.FromHtml(text.Contains("&lt;") ? WebUtility.HtmlDecode(text) : text) : null;
            }
            catch (JsonException) { }   // Not valid: the page's text is used.
        }
        return null;
    }

    private static JsonElement? Posting(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => e.EnumerateArray().Select(Posting).FirstOrDefault(p => p is not null),
        JsonValueKind.Object when e.TryGetProperty("@type", out var type) && type.ToString().Contains("JobPosting") => e,
        JsonValueKind.Object when e.TryGetProperty("@graph", out var graph) => Posting(graph),
        _ => null,
    };

    /// <summary>Comeet, the hiring system of many Israeli companies, writes the job as data in the page.</summary>
    private static string? FromComeet(string html)
    {
        if (Comeet().Match(html) is not { Success: true } m) return null;
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(html[(m.Index + m.Length)..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            if (!doc.RootElement.TryGetProperty("custom_fields", out var fields) || fields.ValueKind != JsonValueKind.Object
                || !fields.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array) return null;
            return Text.Clean(string.Join("\n\n", details.EnumerateArray()
                .Select(d => $"{Str(d, "name")}\n{Text.FromHtml(Str(d, "value"))}")));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>BambooHR's pages are empty without a browser; the job is next to them: acme.bamboohr.com/careers/12/detail.</summary>
    public static Uri? BambooHrData(Uri uri) =>
        uri.Host.EndsWith(".bamboohr.com", StringComparison.OrdinalIgnoreCase) && BambooHrJob().Match(uri.AbsolutePath) is { Success: true } m
            ? new Uri(uri, m.Value + "/detail") : null;

    public static string? FromBambooHr(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("result", out var result)
            && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("jobOpening", out var job) ? Text.FromHtml(Str(job, "description")) : null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The page's text, when it is this one job: it has the job's title at the top and lists what it asks for.</summary>
    private static string? FromText(string html, string role)
    {
        if (Text.FromHtml(NotText().Replace(html, " ")) is not { Length: >= ShortestPosting and <= LongestPage } text) return null;
        if (!AsksFor().IsMatch(text)) return null;
        var words = Word().Matches(role.ToLowerInvariant()).Select(m => m.Value).Distinct().ToList();
        // The title is at the start of the text, or above it in a part left out as the page's header.
        var titles = string.Join(" ", Title().Matches(html).Select(m => Text.FromHtml(m.Groups[2].Value)));
        var start = Word().Matches((text[..Math.Min(1500, text.Length)] + " " + titles).ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        return words.Count > 0 && words.Count(start.Contains) >= 0.75 * words.Count ? text : null;
    }

    private async Task<string?> GetPageAsync(Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd($"Mozilla/5.0 (compatible; JobTracker/{AppInfo.Version})");
        // Asked for "text/html", or without this, Amazon sends a page that only a browser's scripts fill in.
        request.Headers.Accept.ParseAdd("*/*");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxPageBytes];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), ct)) > 0)
            total += read;
        return System.Text.Encoding.UTF8.GetString(buffer, 0, total);
    }

    /// <summary>
    /// The links can come from a web page the user's AI read, and are opened without asking, so never one to this
    /// computer or the home network.
    /// </summary>
    public static HttpClient PublicOnlyClient() => new(new SocketsHttpHandler
    {
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            // Through a proxy, the connection is to the proxy, which may well be on the local network.
            if (host == context.InitialRequestMessage.RequestUri?.Host) addresses = [.. addresses.Where(IsPublic)];
            if (addresses.Length == 0) throw new HttpRequestException($"{host} isn't a public address.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return !(address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.Equals(IPAddress.IPv6Any));
        var b = address.GetAddressBytes();
        return !(b[0] is 0 or 10 or >= 224 || (b[0] == 100 && b[1] is >= 64 and < 128) || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168));
    }

    [GeneratedRegex(@"<script[^>]*application/ld\+json[^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SearchData();

    [GeneratedRegex(@"(?<![A-Za-z_])POSITION_DATA\s*=\s*(?=\{)")]
    private static partial Regex Comeet();

    /// <summary>The parts of a page that aren't the posting: scripts, menus, the footer.</summary>
    [GeneratedRegex(@"<!--.*?-->|<(script|style|svg|noscript|template|nav|header|footer|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NotText();

    [GeneratedRegex(@"\b(?:requirements?|qualifications?|responsibilities|years|what you(?:'|’)?ll)\b|דרישות|ניסיון", RegexOptions.IgnoreCase)]
    private static partial Regex AsksFor();

    [GeneratedRegex(@"<(title|h1)\b[^>]*>(.*?)</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Title();

    [GeneratedRegex(@"^/careers/\d+")]
    private static partial Regex BambooHrJob();

    [GeneratedRegex(@"[\p{L}\p{N}+#]+")]
    private static partial Regex Word();
}
