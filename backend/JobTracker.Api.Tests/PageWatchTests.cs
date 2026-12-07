using JobTracker.Api.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobTracker.Api.Tests;

public class PageWatchTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(200);
    private int _stops;

    private PageWatch Watch(bool enabled = true) => new(enabled, Grace, () => Interlocked.Increment(ref _stops), NullLogger<PageWatch>.Instance);

    [Fact]
    public async Task Stops_a_moment_after_the_last_page_closes()
    {
        var watch = Watch();
        var first = watch.PageOpened();
        var second = watch.PageOpened();
        first.Dispose();
        await Task.Delay(Grace * 3);
        Assert.Equal(0, _stops);   // another page is still open

        second.Dispose();
        second.Dispose();          // closing twice counts once
        await Task.Delay(Grace * 3);
        Assert.Equal(1, _stops);
    }

    [Fact]
    public async Task Keeps_running_when_the_page_comes_back_in_time()
    {
        var watch = Watch();
        watch.PageOpened().Dispose();   // e.g. the page reloads
        using var again = watch.PageOpened();
        await Task.Delay(Grace * 3);
        Assert.Equal(0, _stops);
        Assert.Equal(1, watch.OpenPages);
    }

    [Fact]
    public async Task Never_stops_when_turned_off_or_before_any_page_opened()
    {
        Watch(enabled: false).PageOpened().Dispose();
        _ = Watch();
        await Task.Delay(Grace * 3);
        Assert.Equal(0, _stops);
    }
}

public class PresenceApiTests : IAsyncDisposable
{
    private readonly AppFactory _app = new();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task The_page_keeps_a_connection_open_and_is_told_whether_closing_it_stops_the_app()
    {
        var http = _app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/presence");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        // Tests run without opening a browser, so the app keeps running when the page closes.
        Assert.Equal("data: {\"stopsWhenClosed\":false}", await reader.ReadLineAsync());
    }
}
