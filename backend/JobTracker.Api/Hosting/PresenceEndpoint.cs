namespace JobTracker.Api.Hosting;

/// <summary>Each open page holds /api/presence open, so the program knows when the user has closed it (see PageWatch.cs).</summary>
public static class PresenceEndpoint
{
    /// <summary>The downloaded program stops when its page is closed (StopWhenClosed=false keeps it running;
    /// Docker and development keep running unless StopWhenClosed=true).</summary>
    public static IServiceCollection AddPageWatch(this IServiceCollection services, IConfiguration config, AppEnvironment env) =>
        services.AddSingleton(sp => new PageWatch(
            config.GetValue("StopWhenClosed", env.Standalone),
            TimeSpan.FromSeconds(config.GetValue("StopWhenClosedAfterSeconds", 10.0)),
            () => sp.GetRequiredService<IHostApplicationLifetime>().StopApplication(),
            sp.GetRequiredService<ILogger<PageWatch>>()));

    public static void MapPresenceEndpoint(this RouteGroupBuilder api)
    {
        api.MapGet("/presence", async (HttpContext ctx, PageWatch watch, IHostApplicationLifetime lifetime) =>
        {
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            using var page = watch.PageOpened();
            // Ends when the page closes, or when the app stops (so this connection doesn't hold up stopping).
            using var done = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, lifetime.ApplicationStopping);
            try
            {
                await ctx.Response.WriteAsync($"data: {{\"stopsWhenClosed\":{(watch.Enabled ? "true" : "false")}}}\n\n", done.Token);
                await ctx.Response.Body.FlushAsync(done.Token);
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(25), done.Token);
                    await ctx.Response.WriteAsync(": still here\n\n", done.Token);   // keeps proxies and the browser from timing out
                    await ctx.Response.Body.FlushAsync(done.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        });
    }
}
