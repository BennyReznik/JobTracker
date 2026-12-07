using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobTracker.Api;
using JobTracker.Api.Ai;
using JobTracker.Api.Data;
using JobTracker.Api.Logging;
using JobTracker.Api.Models;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

const string DefaultUrl = "http://localhost:5100";

// "JobTracker mcp": run only the AI connector over stdin/stdout, for AI apps that start
// the program themselves (Claude Desktop, Codex). It uses the same data folder.
if (args is ["mcp", ..])
    return await RunMcpStdio(args[1..]);

// "JobTracker setup <app>": add the connector to an AI app's settings (see Ai/AiToolSetup.cs).
if (args is ["setup", ..])
    return RunSetup(args[1..], DefaultUrl);

// Settings and the web pages (wwwroot) are found next to the program,
// whichever folder it is started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var dataDir = AddDatabase(builder.Services, builder.Configuration);

// Warnings and errors also go to data/logs (the console output stays as it is).
// Not the Windows event log (on by default): it can fail while the program is closing after an error,
// which turned a clear "can't start" message into a crash. The console and the log files are enough.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
AddLogFiles(builder.Logging, dataDir);

// Listen on http://localhost:5100 unless an address was given (--urls, ASPNETCORE_URLS, ...).
// If 5100 is taken (Job Tracker in Docker, or another program), use the next free port.
var addressConfigured =
    !string.IsNullOrEmpty(builder.Configuration["urls"]) ||
    !string.IsNullOrEmpty(builder.Configuration["http_ports"]) ||
    !string.IsNullOrEmpty(builder.Configuration["https_ports"]) ||
    builder.Configuration.GetSection("Kestrel:Endpoints").Exists();
string? portNote = null;
if (!addressConfigured)
{
    var url = FirstFreeUrl(DefaultUrl);
    if (url != DefaultUrl)
        portNote = $"Port {new Uri(DefaultUrl).Port} is in use (by Job Tracker in Docker, another copy, or another program), so this one runs on port {new Uri(url).Port}.";
    builder.WebHost.UseUrls(url);
}

// Run as a downloaded program (not in Docker, not during development):
// print where it runs and open the browser.
var standalone =
    !builder.Environment.IsDevelopment() &&
    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true" &&
    builder.Configuration.GetValue("OpenBrowser", true);

// The downloaded program stops when its browser page is closed (StopWhenClosed=false keeps it running;
// Docker and development keep running unless StopWhenClosed=true).
builder.Services.AddSingleton(sp => new PageWatch(
    builder.Configuration.GetValue("StopWhenClosed", standalone),
    TimeSpan.FromSeconds(builder.Configuration.GetValue("StopWhenClosedAfterSeconds", 10.0)),
    () => sp.GetRequiredService<IHostApplicationLifetime>().StopApplication(),
    sp.GetRequiredService<ILogger<PageWatch>>()));

// Enums travel as camelCase strings: "applied", "interviewing", ...
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

// "About you", which AI apps read for commute estimates and fit notes.
var profileStore = new ProfileStore(dataDir);
builder.Services.AddSingleton(profileStore);
builder.Services.AddSingleton(new ResumeStore(dataDir));
var aiConnection = new AiConnection(dataDir);
builder.Services.AddSingleton(aiConnection);
builder.Services.AddSingleton(sp => new ChatRunner(dataDir, sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<ILogger<ChatRunner>>()));

// The connector for the user's own AI app, at /mcp (see Ai/McpConnector.cs).
builder.Services.AddJobTrackerMcp().WithHttpTransport(o => o.Stateless = true);

// An unexpected error returns a plain 500 problem response; the error is logged with its stack trace.
builder.Services.AddProblemDetails();

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(FileLoggerProvider.AppCategory);
LogCrashes(log);
if (profileStore.RemovedOldSettings)
    log.LogWarning("Deleted ai-settings.json from the data folder: the built-in chat and its API key are no longer used (the \"About you\" text was kept)");

app.UseExceptionHandler();

// Only this app's own page may change data. A web page on another site that tries
// to send requests to localhost is refused (its browser sends a different Origin).
app.Use(async (ctx, next) =>
{
    var method = ctx.Request.Method;
    if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && ctx.Request.Headers.Origin is [{ } origin]
        && !(Uri.TryCreate(origin, UriKind.Absolute, out var o)
             && string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    // An AI app talking to the connector: the page can stop pointing to "Connect your AI".
    if (HttpMethods.IsPost(method) && ctx.Request.Path.StartsWithSegments("/mcp"))
        aiConnection.MarkUsed();
    await next();
});

// Create the database on first start, or upgrade it to this version (see Data/DatabaseSetup.cs).
try
{
    using var scope = app.Services.CreateScope();
    await DatabaseSetup.MigrateAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
}
catch (Exception ex)
{
    log.LogCritical(ex, "Could not open the database in {DataDirectory}", dataDir);
    return StartFailed($"Could not open the database in {dataDir}: {ex.Message}",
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

app.MapMcp("/mcp");

// What the "Connect your AI" screen needs to show setup steps.
var inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
app.MapGet("/api/ai/connect", () =>
{
    var (command, commandArgs) = AiToolSetup.StdioCommand(Environment.ProcessPath ?? "JobTracker");
    return new
    {
        InContainer = inContainer,
        // In Docker the AI app's settings are on the host, out of reach, so the page shows them to copy instead.
        CanSetup = !inContainer,
        ProgramPath = command,
        ProgramArgs = commandArgs,
        OperatingSystem = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
    };
});

// Whether an AI app has used the connector yet; until then the page hints at "Connect your AI".
app.MapGet("/api/ai/status", (AiConnection connection) =>
    connection.FirstUsedUtc is { } since ? new AiStatusDto(true, since) : new AiStatusDto(false, null));

// "Set it up for me": add the connector to the chosen AI app's settings on this computer.
app.MapPost("/api/ai/setup/{tool}", (string tool, HttpRequest request) =>
{
    if (inContainer)
        return Results.Problem("Running in Docker, the tracker can't change your AI app's settings. Copy them from this screen instead.", statusCode: 400);
    var url = $"{request.Scheme}://{request.Host}/mcp";
    var result = AiToolSetup.Run(tool, url, Environment.ProcessPath ?? "JobTracker");
    log.Log(result.Ok ? LogLevel.Information : LogLevel.Warning, "Set up {Tool}: {Ok}", tool, result.Ok ? "done" : "failed");
    return Results.Ok(result);
});

var api = app.MapGroup("/api");

// ---- Jobs ---------------------------------------------------------------

api.MapGet("/jobs", async (AppDbContext db) =>
    await db.Jobs.AsNoTracking().OrderByDescending(j => j.UpdatedUtc).ToListAsync());

api.MapGet("/jobs/{id:guid}", async (Guid id, AppDbContext db) =>
    await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id) is { } job
        ? Results.Ok(job)
        : Results.NotFound());

api.MapPost("/jobs", async (JobInput input, AppDbContext db) =>
{
    if (JobRules.Validate(input) is { } errors) return Results.ValidationProblem(errors);

    var job = new Job();
    JobRules.Apply(job, input);
    db.Jobs.Add(job);
    await db.SaveChangesAsync();
    return Results.Created($"/api/jobs/{job.Id}", job);
});

api.MapPut("/jobs/{id:guid}", async (Guid id, JobInput input, HttpRequest request, AppDbContext db) =>
{
    if (JobRules.Validate(input) is { } errors) return Results.ValidationProblem(errors);

    var job = await db.Jobs.FindAsync(id);
    if (job is null) return Results.NotFound();

    // The page sends the version it opened (If-Match: "<updatedUtc>"). If the job changed since,
    // for example because the user's AI app updated it, don't overwrite that: return the current job.
    if (JobRules.IsStale(request.Headers.IfMatch, job)) return Results.Conflict(job);

    JobRules.Apply(job, input);
    await db.SaveChangesAsync();
    return Results.Ok(job);
});

api.MapDelete("/jobs/{id:guid}", async (Guid id, AppDbContext db) =>
{
    var job = await db.Jobs.FindAsync(id);
    if (job is null) return Results.NotFound();

    db.Jobs.Remove(job);
    await db.SaveChangesAsync();
    return Results.NoContent();
});

// ---- Settings (the "leaving between" window) -----------------------------

api.MapGet("/settings", async (AppDbContext db) =>
    await db.Settings.AsNoTracking().FirstAsync());

api.MapPut("/settings", async (SettingsInput input, AppDbContext db) =>
{
    if (!IsTime(input.LeaveFrom) || !IsTime(input.LeaveTo))
        return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["leave"] = ["Times must look like HH:mm."]
        });

    var settings = await db.Settings.FirstAsync();
    settings.LeaveFrom = input.LeaveFrom;
    settings.LeaveTo = input.LeaveTo;
    await db.SaveChangesAsync();
    return Results.Ok(settings);
});

// ---- About you (read by AI apps through the connector) ------------------------

api.MapGet("/profile", (ProfileStore store) => new ProfileDto(store.Get()));

api.MapPut("/profile", (ProfileDto input, ProfileStore store) =>
{
    store.Set(input.Profile);
    return Results.Ok(new ProfileDto(store.Get()));
});
// ---- Resume (read by AI apps to judge fit and draft cover letters) -------------

static object ResumeDto(ResumeStore.Resume? r) => r is null
    ? new { hasResume = false }
    : new { hasResume = true, r.FileName, r.SavedUtc, Words = r.Text.Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length, r.Text };

api.MapGet("/resume", (ResumeStore store) => ResumeDto(store.Get()));

// Upload a .pdf, .docx, .txt or .md file; only its text is kept.
api.MapPost("/resume/upload", async (IFormFile file, ResumeStore store) =>
{
    if (file.Length > 10 * 1024 * 1024)
        return Results.Problem("The file is larger than 10 MB.", statusCode: 400);
    try
    {
        await using var s = file.OpenReadStream();
        var text = ResumeStore.ExtractText(file.FileName, s);
        return Results.Ok(ResumeDto(store.Set(file.FileName, text)));
    }
    catch (InvalidDataException ex)
    {
        return Results.Problem(ex.Message, statusCode: 400);
    }
}).DisableAntiforgery();

// Paste or edit the text.
api.MapPut("/resume", (ResumeTextDto input, ResumeStore store) =>
{
    try
    {
        return Results.Ok(ResumeDto(store.Set(input.FileName ?? "Pasted text", input.Text ?? "")));
    }
    catch (InvalidDataException ex)
    {
        return Results.Problem(ex.Message, statusCode: 400);
    }
});

api.MapDelete("/resume", (ResumeStore store) =>
{
    store.Clear();
    return Results.NoContent();
});

// ---- Chat window: the user's own AI tool answers inside the page (see Ai/ChatRunner.cs) ----

// Which AI tools are installed on this computer, for the chat's agent picker.
api.MapGet("/chat/status", (ChatRunner chat) => new ChatStatusDto(
    chat.Agents.Select(a => new ChatAgentDto(a.Id, a.Name, a.FindProgram() is not null, a.SetupSteps)).ToArray(),
    inContainer));

api.MapPost("/chat", async (ChatRequestDto input, HttpContext ctx, ChatRunner chat, IServer server) =>
{
    if (string.IsNullOrWhiteSpace(input.Message) || chat.Agent(input.Agent ?? "claude") is not { } agent)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    // The reply streams back as server-sent events: text pieces, tools in use, then done or error.
    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    async Task Emit(ChatEvent ev)
    {
        await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize<object>(ev, json)}\n\n", ctx.RequestAborted);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
    }
    await chat.RunAsync(agent, input.Message.Trim(), input.SessionId, ConnectorUrl(server), Emit, ctx.RequestAborted);
});

// ---- Each open page holds this connection, so the program knows when the user has closed it (see PageWatch.cs) ----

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

app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = (app.Urls.FirstOrDefault() ?? DefaultUrl)
        .Replace("://[::]", "://localhost")
        .Replace("://0.0.0.0", "://localhost")
        .Replace("://+", "://localhost")
        .Replace("://*", "://localhost");
    log.LogInformation("Job Tracker {Version} started at {Url}, data folder {DataDirectory}", AppInfo.Version, url, dataDir);
    if (portNote is not null) log.LogInformation("{PortNote}", portNote);
    if (standalone)
    {
        Console.WriteLine();
        if (portNote is not null) Console.WriteLine($"  {portNote}");
        Console.WriteLine($"  Job Tracker is running at {url}");
        Console.WriteLine($"  Your data is in {dataDir}");
        Console.WriteLine(app.Services.GetRequiredService<PageWatch>().Enabled
            ? "  It stops when you close it in the browser (or close this window, or press Ctrl+C)."
            : "  Close this window (or press Ctrl+C) to stop it.");
        Console.WriteLine();
        OpenInBrowser(url);
    }
});
app.Lifetime.ApplicationStopped.Register(() => log.LogInformation("Job Tracker {Version} stopped", AppInfo.Version));

try
{
    await app.RunAsync();
}
catch (IOException ex) when (ex.InnerException is AddressInUseException)
{
    TryLog(() => log.LogCritical(ex, "Could not start: the address is already in use"));
    return StartFailed($"Could not start: {ex.Message}",
        "Job Tracker may already be running; if so, just open it in your browser.",
        "Otherwise start it on another port, for example:  JobTracker --urls http://localhost:5200");
}
catch (Exception ex)
{
    TryLog(() => log.LogCritical(ex, "Job Tracker stopped because of an error"));
    return StartFailed($"Job Tracker stopped because of an error: {ex.Message}",
        $"Details are in {Path.Combine(dataDir, "logs")}.");
}
return 0;

// ---- helpers ---------------------------------------------------------------

// SQLite: the whole database is one file, data/jobs.db next to the program by default.
// Set DataDirectory (appsettings.json, environment variable or --DataDirectory=...) to
// keep it elsewhere; a relative path is taken from the folder the program is started in.
static string AddDatabase(IServiceCollection services, IConfiguration config)
{
    var dataDir = config["DataDirectory"] is { Length: > 0 } configuredDir
        ? Path.GetFullPath(configuredDir)
        : Path.Combine(AppContext.BaseDirectory, "data");
    Directory.CreateDirectory(dataDir);
    var connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(dataDir, "jobs.db"),
    }.ToString();
    services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
    return dataDir;
}

static async Task<int> RunMcpStdio(string[] args)
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
    });
    // stdout carries the protocol, so every log line goes to stderr.
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Logging.SetMinimumLevel(LogLevel.Warning);

    var dataDir = AddDatabase(builder.Services, builder.Configuration);
    AddLogFiles(builder.Logging, dataDir);
    builder.Services.AddSingleton(new ProfileStore(dataDir));
    builder.Services.AddSingleton(new ResumeStore(dataDir));
    builder.Services.AddJobTrackerMcp().WithStdioServerTransport();

    var host = builder.Build();
    var log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(FileLoggerProvider.AppCategory);
    LogCrashes(log);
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

// Warnings and errors from every part of the app, plus its own start and stop lines,
// go to data/logs/jobtracker-yyyy-MM-dd.log (see Logging/FileLoggerProvider.cs).
static void AddLogFiles(ILoggingBuilder logging, string dataDir) =>
    logging.AddProvider(new FileLoggerProvider(Path.Combine(dataDir, "logs")));

static void LogCrashes(ILogger log)
{
    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        TryLog(() => log.LogCritical(e.ExceptionObject as Exception, "Unhandled error; the program is closing"));
    TaskScheduler.UnobservedTaskException += (_, e) =>
        TryLog(() => log.LogError(e.Exception, "Unhandled error in a background task"));
}

// Logging an error must never cause a second one (for example while the program is closing).
static void TryLog(Action write)
{
    try { write(); }
    catch { /* nothing more we can do; the message is still shown in the window */ }
}

// The default address, or the next free port after it (up to 20 tries) if something else uses it.
static string FirstFreeUrl(string defaultUrl)
{
    var start = new Uri(defaultUrl).Port;
    for (var port = start; port < start + 20; port++)
        if (IsPortFree(port))
            return new UriBuilder(defaultUrl) { Port = port }.Uri.ToString().TrimEnd('/');
    return defaultUrl;   // all taken: try the default and explain if it fails
}

static bool IsPortFree(int port)
{
    try
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        listener.Start();
        listener.Stop();
        return true;
    }
    catch (System.Net.Sockets.SocketException)
    {
        return false;
    }
}

// The program can't start: say why in the window, and keep it open so the message can be read.
static int StartFailed(params string[] lines)
{
    Console.Error.WriteLine();
    foreach (var line in lines)
        Console.Error.WriteLine($"  {line}");
    Console.Error.WriteLine();
    if (!Console.IsInputRedirected && Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
    {
        Console.Error.WriteLine("  Press Enter to close this window.");
        Console.ReadLine();
    }
    return 1;
}

static void OpenInBrowser(string url)
{
    try
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start("open", url);
        else
            Process.Start("xdg-open", url);
    }
    catch
    {
        // No browser available; the address is printed in the window.
    }
}

// The connector's address as seen from this computer, for the chat's Claude Code. In Docker that's the
// container's own port (8080), not the one the browser uses.
static string ConnectorUrl(IServer server)
{
    var address = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault() ?? DefaultUrl;
    address = address.Replace("://+", "://localhost").Replace("://*", "://localhost");
    var uri = new UriBuilder(address);
    if (uri.Host is "[::]" or "::" or "0.0.0.0") uri.Host = "localhost";
    uri.Path = "/mcp";
    return uri.Uri.ToString();
}

static bool IsTime(string? s) => TimeOnly.TryParseExact(s, "HH:mm", out _);


static int RunSetup(string[] args, string defaultUrl)
{
    var exe = Environment.ProcessPath ?? "JobTracker";
    var urlArg = args.FirstOrDefault(a => a.StartsWith("--url=", StringComparison.Ordinal))?["--url=".Length..];
    var tools = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
    if (tools.Length == 0)
    {
        Console.WriteLine("Connect Job Tracker to the AI app you already use. Run:");
        Console.WriteLine();
        Console.WriteLine("  JobTracker setup <app>      (one or more of the names below)");
        Console.WriteLine();
        foreach (var t in AiToolSetup.Tools)
            Console.WriteLine($"  {t.Id,-16}{t.Name}");
        Console.WriteLine();
        Console.WriteLine("Settings files are backed up before they're changed, and only the job-tracker entry is added.");
        Console.WriteLine($"If Job Tracker runs on another port, add --url=http://localhost:5200/mcp (default {defaultUrl}/mcp).");
        return 0;
    }

    var ok = true;
    foreach (var tool in tools)
    {
        var name = AiToolSetup.Tools.FirstOrDefault(t => t.Id == tool)?.Name ?? tool;
        var result = AiToolSetup.Run(tool, urlArg ?? $"{defaultUrl}/mcp", exe);
        Console.WriteLine($"{name}: {(result.Ok ? "done" : "not done")}");
        foreach (var line in result.Message.Split('\n'))
            Console.WriteLine($"  {line}");
        Console.WriteLine();
        ok &= result.Ok;
    }
    return ok ? 0 : 1;
}

record ProfileDto(string? Profile);
record ResumeTextDto(string? FileName, string? Text);
record AiStatusDto(bool Connected, DateTime? SinceUtc);
record ChatAgentDto(string Id, string Name, bool Installed, string[] SetupSteps);
record ChatStatusDto(ChatAgentDto[] Agents, bool InContainer);
record ChatRequestDto(string? Message, string? SessionId, string? Agent);

// Lets the tests start the app (WebApplicationFactory<Program>).
public partial class Program;
