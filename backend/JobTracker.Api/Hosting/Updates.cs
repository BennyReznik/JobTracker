using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace JobTracker.Api.Hosting;

/// <summary>
/// A newer release than the one running: its version, its page, the download for this computer if it has one, and
/// that file's SHA-256 as GitHub lists it (lowercase hex). The in-app update needs the SHA-256 to check the download.
/// </summary>
public record NewVersion(string Version, string Url, string? Download = null, string? Sha256 = null);

/// <summary>
/// For the downloaded program: asks GitHub whether a newer release is out, so the page can say so: when the page
/// first asks, and again when it asks 6 hours or more after that, so a program left running still hears of a release.
/// Only GitHub's own address is asked, with nothing about you or your jobs. Offline or any error: no notice.
/// Docker and development don't ask (they update another way).
/// </summary>
public class Updates(HttpClient http, string current, bool ask, string? rid = null, Func<DateTime>? clock = null)
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);
    public const string LatestRelease = "https://api.github.com/repos/BennyReznik/JobTracker/releases/latest";
    public const string GitHub = "https://github.com/";

    // For trying an update end to end: UPDATE_RELEASE_URL points at another release description (such as a local
    // file server), and its links may then be on that server. Unset, only GitHub is asked and trusted.
    private static readonly string? TestRelease = Environment.GetEnvironmentVariable("UPDATE_RELEASE_URL");
    private static string Trusted => TestRelease is { } url ? new Uri(url).GetLeftPart(UriPartial.Authority) + "/" : GitHub;

    private readonly string _rid = rid ?? RuntimeInformation.RuntimeIdentifier;
    private readonly Lock _gate = new();
    private Task<NewVersion?>? _check;
    private DateTime _askedAt;

    /// <summary>The newer release, or null. GitHub is asked the first time, then at most once every 6 hours.</summary>
    public Task<NewVersion?> CheckAsync()
    {
        var now = (clock ?? (() => DateTime.UtcNow))();
        lock (_gate)
        {
            if (_check is null || now - _askedAt >= CheckEvery) (_check, _askedAt) = (AskAsync(), now);
            return _check;
        }
    }

    private async Task<NewVersion?> AskAsync()
    {
        if (!ask || !Version.TryParse(current, out var running)) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, TestRelease ?? LatestRelease);
            request.Headers.UserAgent.ParseAdd($"JobTracker/{current}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request);
            return response.IsSuccessStatusCode ? Newer(await response.Content.ReadAsStringAsync(), running, _rid, Trusted) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException
                                      or UriFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The release in GitHub's answer, if it's newer than current. Tags look like v1.7.0. Download is the release's
    /// JobTracker-{rid}.zip or .tar.gz (rid is this program's platform, such as win-x64), or null if it has none.
    /// Sha256 comes from that file's "digest" ("sha256:..."). Links must start with trusted (GitHub, unless testing).
    /// </summary>
    public static NewVersion? Newer(string releaseJson, Version current, string rid = "", string trusted = GitHub)
    {
        var release = JsonNode.Parse(releaseJson);
        var tag = release?["tag_name"]?.GetValue<string>();
        var url = release?["html_url"]?.GetValue<string>();
        if (tag is null || url is null || !url.StartsWith(trusted)) return null;
        if (!Version.TryParse(tag.TrimStart('v'), out var latest)) return null;
        if (Normal(latest) <= Normal(current)) return null;
        string[] names = [$"JobTracker-{rid}.zip", $"JobTracker-{rid}.tar.gz"];
        var asset = (release?["assets"] as JsonArray ?? []).FirstOrDefault(a =>
            a?["name"]?.GetValue<string>() is { } name && names.Contains(name)
            && a["browser_download_url"]?.GetValue<string>() is { } u && u.StartsWith(trusted));
        var download = asset?["browser_download_url"]?.GetValue<string>();
        var digest = asset?["digest"]?.GetValue<string>();
        var sha256 = digest is { Length: 71 } && digest.StartsWith("sha256:") && digest[7..].All(char.IsAsciiHexDigit)
            ? digest[7..].ToLowerInvariant() : null;
        return new NewVersion(Normal(latest).ToString(3), url, download, sha256);
    }

    // 1.7 and 1.7.0 are the same version; the fourth part (revision) isn't used.
    public static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
