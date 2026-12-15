using JobTracker.Api.Connector;
using JobTracker.Api.Data;
using JobTracker.Api.Hosting;
using JobTracker.Api.Profile;
using JobTracker.Api.Search;

namespace JobTracker.Api.Commands;

/// <summary>
/// "JobTracker mcp": run only the AI connector over stdin/stdout, for AI apps that start
/// the program themselves (Claude Desktop, Codex). It uses the same data folder.
/// </summary>
public static class McpCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        var dataDir = AppEnvironment.DataDirectoryFrom(builder.Configuration);

        // stdout carries the protocol, so every log line goes to stderr.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        DesktopHost.AddLogFiles(builder.Logging, dataDir);

        builder.Services.AddJobTrackerDatabase(dataDir);
        builder.Services.AddSingleton(new ProfileStore(dataDir));
        builder.Services.AddSingleton(new ResumeStore(dataDir));
        // The AI can watch companies and check their boards; the app reads them on its own when it runs.
        builder.Services.AddJobSearch(runOnTimer: false);
        builder.Services.AddJobTrackerMcp().WithStdioServerTransport();

        var host = builder.Build();
        var log = DesktopHost.AppLog(host.Services);
        DesktopHost.LogCrashes(log);
        try
        {
            using (var scope = host.Services.CreateScope())
                await DatabaseSetup.MigrateAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
            log.LogInformation("Job Tracker {Version} AI connector (mcp command) started, data folder {DataDirectory}", AppInfo.Version, dataDir);
            // An AI app started the connector, so it's set up: the page stops pointing to "Connect your AI".
            new AiConnection(dataDir).MarkUsed();
            await host.RunAsync();
            log.LogInformation("Job Tracker {Version} AI connector (mcp command) stopped", AppInfo.Version);
            return 0;
        }
        catch (Exception ex)
        {
            log.LogCritical(ex, "The AI connector (mcp command) stopped because of an error");
            return 1;
        }
    }
}
