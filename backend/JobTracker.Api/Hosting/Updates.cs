using System.Text.Json.Nodes;

namespace JobTracker.Api.Hosting;

/// <summary>A newer release than the one running: its version and the page to download it from.</summary>
public record NewVersion(string Version, string Url);

/// <summary>
/// For the downloaded program: asks GitHub once per start whether a newer release is out, so the page can say so.
/// Only GitHub's own address is asked, with nothing about you or your jobs. Offline or any error: no notice.
/// Docker and development don't ask (they update another way).
/// </summary>
public class Updates(HttpClient http, string current, bool ask)
{
    public const string LatestRelease = "https://api.github.com/repos/BennyReznik/JobTracker/releases/latest";

    private Task<NewVersion?>? _check;

    /// <summary>The newer release, or null. GitHub is asked only the first time.</summary>
    public Task<NewVersion?> CheckAsync() => _check ??= AskAsync();

    private async Task<NewVersion?> AskAsync()
    {
        if (!ask || !Version.TryParse(current, out var running)) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
            request.Headers.UserAgent.ParseAdd($"JobTracker/{current}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request);
            return response.IsSuccessStatusCode ? Newer(await response.Content.ReadAsStringAsync(), running) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The release in GitHub's answer, if it's newer than current. Tags look like v1.7.0.</summary>
    public static NewVersion? Newer(string releaseJson, Version current)
    {
        var release = JsonNode.Parse(releaseJson);
        var tag = release?["tag_name"]?.GetValue<string>();
        var url = release?["html_url"]?.GetValue<string>();
        if (tag is null || url is null || !url.StartsWith("https://github.com/")) return null;
        if (!Version.TryParse(tag.TrimStart('v'), out var latest)) return null;
        return Normal(latest) > Normal(current) ? new NewVersion(Normal(latest).ToString(3), url) : null;
    }

    // 1.7 and 1.7.0 are the same version; the fourth part (revision) isn't used.
    private static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}

public static class UpdateEndpoint
{
    /// <summary>GET /api/update: 200 with the newer release and the running version, or 204 when there's none.</summary>
    public static void MapUpdateEndpoint(this RouteGroupBuilder api) =>
        api.MapGet("/update", async (Updates updates) => await updates.CheckAsync() is { } newer
            ? Results.Ok(new { newer.Version, newer.Url, Current = AppInfo.Version })
            : Results.NoContent());
}
