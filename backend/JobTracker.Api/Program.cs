using System.Text.Json;
using System.Text.Json.Serialization;
using JobTracker.Api.Chat;
using JobTracker.Api.Commands;
using JobTracker.Api.Connector;
using JobTracker.Api.Data;
using JobTracker.Api.Hosting;
using JobTracker.Api.Jobs;
using JobTracker.Api.Profile;

// Puts the app together. The parts live in their folders:
//   Jobs/       the job list and the "leaving between" setting
//   Profile/    "About you" and the resume
//   Chat/       the chat window, answered by the user's own AI tool
//   Connector/  the MCP connector other AI apps use, and setting them up
//   Hosting/    running on the user's computer: ports, browser, logs, stopping when the page closes
//   Commands/   "JobTracker mcp" and "JobTracker setup"
//   Data/, Models/  the database

if (args is ["mcp", ..])
    return await McpCommand.RunAsync(args[1..]);
// The downloaded Windows program has no console window (see Hosting/DesktopWindow.cs). Started from a terminal it
// writes there; options that keep it running with no page to close get a window, so it can be stopped.
DesktopWindow.Init(keepWindow: args is not ["setup", ..] && DesktopHost.KeepsRunningWithoutPage(args));
if (args is ["setup", ..])
    return SetupCommand.Run(args[1..]);

// Settings and the web pages (wwwroot) are found next to the program, whichever folder it is started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
var env = AppEnvironment.From(builder.Configuration, builder.Environment);
// Started again (say, a second double-click) while it's running with the same data: open that one instead.
if (env.Standalone && DesktopHost.OpenIfRunning(builder, env))
    return 0;
DesktopHost.AddLogging(builder.Logging, env.DataDirectory);
var portNote = DesktopHost.ChooseAddress(builder);

var services = builder.Services;
services.AddSingleton(env);
services.AddJobTrackerDatabase(env.DataDirectory);
services.AddPageWatch(builder.Configuration, env);
// The downloaded program asks GitHub once whether a newer version is out (see Hosting/Updates.cs).
services.AddSingleton(new Updates(new HttpClient { Timeout = TimeSpan.FromSeconds(5) }, AppInfo.Version, ask: env.Standalone));
var profileStore = new ProfileStore(env.DataDirectory);
services.AddSingleton(profileStore);
services.AddSingleton(new ResumeStore(env.DataDirectory));
services.AddSingleton(new AiConnection(env.DataDirectory));
services.AddSingleton(sp => new ChatRunner(env.DataDirectory, sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<ILogger<ChatRunner>>()));
// The connector for the user's own AI app, at /mcp (see Connector/McpConnector.cs).
services.AddJobTrackerMcp().WithHttpTransport(o => o.Stateless = true);
// Enums travel as camelCase strings: "applied", "interviewing", ...
services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
// An unexpected error returns a plain 500 problem response; the error is logged with its stack trace.
services.AddProblemDetails();

var app = builder.Build();
var log = DesktopHost.AppLog(app.Services);
DesktopHost.LogCrashes(log);
if (profileStore.RemovedOldSettings)
    log.LogWarning("Deleted ai-settings.json from the data folder: the built-in chat and its API key are no longer used (the \"About you\" text was kept)");

app.UseExceptionHandler();
app.UseSameOriginWrites();
app.UseConnectorUseTracking();

// Create the database on first start, or upgrade it to this version (see Data/DatabaseSetup.cs).
try
{
    using var scope = app.Services.CreateScope();
    await DatabaseSetup.MigrateAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
}
catch (Exception ex)
{
    log.LogCritical(ex, "Could not open the database in {DataDirectory}", env.DataDirectory);
    return DesktopHost.StartFailed($"Could not open the database in {env.DataDirectory}: {ex.Message}",
        "Check that the folder can be written to and that no other program has jobs.db locked.");
}

// The Angular app (wwwroot). index.html is always revalidated so a new version
// shows up on a normal refresh; the JS/CSS files have hashed names and can be cached.
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name == "index.html")
            ctx.Context.Response.Headers.CacheControl = "no-cache";
    },
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
// Which app this is and where its data is, so a second copy can open this one (DesktopHost.OpenIfRunning); and for
// the downloaded program, whether the data was copied from an older copy. The page says that once, as there's no window.
app.MapGet("/api/app", () => new
{
    name = "JobTracker",
    standalone = env.Standalone,
    dataDirectory = env.Standalone ? env.DataDirectory : null,
    copiedFrom = env.Standalone ? DataFolder.CopiedFrom : null,
});
app.MapMcp("/mcp");

var api = app.MapGroup("/api");
api.MapJobEndpoints();
api.MapProfileEndpoints();
api.MapChatEndpoints();
api.MapConnectorEndpoints();
api.MapPresenceEndpoint();
api.MapUpdateEndpoint();

DesktopHost.AnnounceWhenStarted(app, env, portNote, log);
return await DesktopHost.RunAsync(app, env, log);

// Lets the tests start the app (WebApplicationFactory<Program>).
public partial class Program;
