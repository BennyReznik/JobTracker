using System.Net;
using JobTracker.Api.Hosting;

namespace JobTracker.Api.Tests;

public class UpdatesTests
{
    private const string Release = """{"tag_name":"v1.7.0","html_url":"https://github.com/BennyReznik/JobTracker/releases/tag/v1.7.0"}""";

    [Fact]
    public void A_newer_release_is_offered_the_same_or_an_older_one_is_not()
    {
        Assert.Equal(new NewVersion("1.7.0", "https://github.com/BennyReznik/JobTracker/releases/tag/v1.7.0"),
            Updates.Newer(Release, new Version(1, 6, 3)));
        Assert.Null(Updates.Newer("""{"tag_name":"v1.7","html_url":"https://github.com/x"}""", new Version(1, 7, 0)));
        Assert.Null(Updates.Newer("""{"tag_name":"v1.6.2","html_url":"https://github.com/x"}""", new Version(1, 6, 3)));
    }

    [Fact]
    public void An_odd_tag_or_a_link_outside_GitHub_is_not_offered()
    {
        Assert.Null(Updates.Newer("""{"tag_name":"latest","html_url":"https://github.com/x"}""", new Version(1, 6, 3)));
        Assert.Null(Updates.Newer("""{"tag_name":"v9.0.0","html_url":"https://example.com/x"}""", new Version(1, 6, 3)));
    }

    [Fact]
    public async Task Asks_GitHub_once_and_only_when_asking_is_on()
    {
        var handler = new Answer(Release);
        var updates = new Updates(new HttpClient(handler), "1.6.3", ask: true);
        Assert.Equal("1.7.0", (await updates.CheckAsync())?.Version);
        Assert.Equal("1.7.0", (await updates.CheckAsync())?.Version);
        Assert.Equal(1, handler.Calls);

        var off = new Answer(Release);
        Assert.Null(await new Updates(new HttpClient(off), "1.6.3", ask: false).CheckAsync());
        Assert.Equal(0, off.Calls);
    }

    [Fact]
    public async Task No_notice_when_GitHub_cannot_be_reached()
    {
        var updates = new Updates(new HttpClient(new Answer(null)), "1.6.3", ask: true);
        Assert.Null(await updates.CheckAsync());
    }

    [Fact]
    public async Task The_page_gets_no_notice_outside_the_downloaded_program()
    {
        await using var app = new AppFactory();
        var response = await app.CreateClient().GetAsync("/api/update");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>Stands in for GitHub: the release JSON, or no connection when null.</summary>
    private sealed class Answer(string? json) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (json is null) throw new HttpRequestException("offline");
            Assert.Equal(Updates.LatestRelease, request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
