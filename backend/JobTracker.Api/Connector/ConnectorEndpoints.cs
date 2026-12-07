using JobTracker.Api.Hosting;

namespace JobTracker.Api.Connector;

/// <summary>The "Connect another AI app" screen (/api/ai/...): setup steps, setup, and whether an AI app has connected.</summary>
public static class ConnectorEndpoints
{
    public static void MapConnectorEndpoints(this RouteGroupBuilder api)
    {
        // What the screen needs to show setup steps.
        api.MapGet("/ai/connect", (AppEnvironment env) =>
        {
            var (command, commandArgs) = AiToolSetup.StdioCommand(Environment.ProcessPath ?? "JobTracker");
            return new
            {
                env.InContainer,
                // In Docker the AI app's settings are on the host, out of reach, so the page shows them to copy instead.
                CanSetup = !env.InContainer,
                ProgramPath = command,
                ProgramArgs = commandArgs,
                OperatingSystem = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
            };
        });

        // Whether an AI app has used the connector yet; until then the page hints at the chat.
        api.MapGet("/ai/status", (AiConnection connection) =>
            connection.FirstUsedUtc is { } since ? new AiStatusDto(true, since) : new AiStatusDto(false, null));

        // "Set it up for me": add the connector to the chosen AI app's settings on this computer.
        api.MapPost("/ai/setup/{tool}", (string tool, HttpRequest request, AppEnvironment env, ILoggerFactory logs) =>
        {
            if (env.InContainer)
                return Results.Problem("Running in Docker, the tracker can't change your AI app's settings. Copy them from this screen instead.", statusCode: 400);
            var url = $"{request.Scheme}://{request.Host}/mcp";
            var result = AiToolSetup.Run(tool, url, Environment.ProcessPath ?? "JobTracker");
            logs.CreateLogger(FileLoggerProvider.AppCategory)
                .Log(result.Ok ? LogLevel.Information : LogLevel.Warning, "Set up {Tool}: {Ok}", tool, result.Ok ? "done" : "failed");
            return Results.Ok(result);
        });
    }

    /// <summary>An AI app talking to the connector: the page can stop pointing to "Connect your AI".</summary>
    public static IApplicationBuilder UseConnectorUseTracking(this IApplicationBuilder app)
    {
        var connection = app.ApplicationServices.GetRequiredService<AiConnection>();
        return app.Use(async (ctx, next) =>
        {
            if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.StartsWithSegments("/mcp"))
                connection.MarkUsed();
            await next();
        });
    }
}

public record AiStatusDto(bool Connected, DateTime? SinceUtc);
