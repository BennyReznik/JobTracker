using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobTracker.Api.Ai;
using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.AspNetCore.Connections;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

const string DefaultUrl = "http://localhost:5100";

// "JobTracker mcp": run only the AI connector over stdin/stdout, for AI apps that start
// the program themselves (Claude Desktop, Codex). It uses the same data folder.
if (args is ["mcp", ..])
    return await RunMcpStdio(args[1..]);

// Settings and the web pages (wwwroot) are found next to the program,
// whichever folder it is started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var dataDir = AddDatabase(builder.Services, builder.Configuration);

// Listen on http://localhost:5100 unless an address was given (--urls, ASPNETCORE_URLS, ...).
var addressConfigured =
    !string.IsNullOrEmpty(builder.Configuration["urls"]) ||
    !string.IsNullOrEmpty(builder.Configuration["http_ports"]) ||
    !string.IsNullOrEmpty(builder.Configuration["https_ports"]) ||
    builder.Configuration.GetSection("Kestrel:Endpoints").Exists();
if (!addressConfigured)
    builder.WebHost.UseUrls(DefaultUrl);

// Run as a downloaded program (not in Docker, not during development):
// print where it runs and open the browser.
var standalone =
    !builder.Environment.IsDevelopment() &&
    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true" &&
    builder.Configuration.GetValue("OpenBrowser", true);

// Enums travel as camelCase strings: "applied", "interviewing", ...
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

// The AI assistant (optional; needs the user's own Claude API key).
builder.Services.AddSingleton(new AiSettingsStore(dataDir));
builder.Services.AddSingleton<ChatService>();

// The connector for the user's own AI app, at /mcp (see Ai/McpConnector.cs).
builder.Services.AddJobTrackerMcp().WithHttpTransport(o => o.Stateless = true);

var app = builder.Build();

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
    await next();
});

// Create the tables on first start. (For a schema that will keep evolving,
// switch to EF Core migrations: `dotnet ef migrations add Initial`.)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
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
app.MapGet("/api/ai/connect", () => new
{
    InContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true",
    ProgramPath = Environment.ProcessPath,
    OperatingSystem = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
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

api.MapPut("/jobs/{id:guid}", async (Guid id, JobInput input, AppDbContext db) =>
{
    if (JobRules.Validate(input) is { } errors) return Results.ValidationProblem(errors);

    var job = await db.Jobs.FindAsync(id);
    if (job is null) return Results.NotFound();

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

// ---- AI assistant ------------------------------------------------------------

api.MapGet("/ai/settings", (AiSettingsStore store) => store.View());

api.MapPut("/ai/settings", (AiSettingsInput input, AiSettingsStore store) =>
{
    var s = store.Load();
    if (input.ApiKey is not null) s.ApiKey = string.IsNullOrWhiteSpace(input.ApiKey) ? null : input.ApiKey.Trim();
    if (input.Model is not null) s.Model = string.IsNullOrWhiteSpace(input.Model) ? null : input.Model.Trim();
    if (input.Profile is not null) s.Profile = string.IsNullOrWhiteSpace(input.Profile) ? null : input.Profile.Trim();
    store.Save(s);
    return Results.Ok(store.View());
});

api.MapPost("/chat", async (ChatRequest request, ChatService chat, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = ["Write a message."] });
    try
    {
        return Results.Ok(await chat.Send(request.ConversationId, request.Message.Trim(), ct));
    }
    catch (ChatException ex)
    {
        return Results.Problem(ex.Message, statusCode: ex.StatusCode);
    }
});

api.MapDelete("/chat/{id}", (string id, ChatService chat) =>
{
    chat.Forget(id);
    return Results.NoContent();
});

if (standalone)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = (app.Urls.FirstOrDefault() ?? DefaultUrl)
            .Replace("://[::]", "://localhost")
            .Replace("://0.0.0.0", "://localhost")
            .Replace("://+", "://localhost")
            .Replace("://*", "://localhost");
        Console.WriteLine();
        Console.WriteLine($"  Job Tracker is running at {url}");
        Console.WriteLine($"  Your data is in {dataDir}");
        Console.WriteLine("  Close this window (or press Ctrl+C) to stop it.");
        Console.WriteLine();
        OpenInBrowser(url);
    });
}

try
{
    await app.RunAsync();
}
catch (IOException ex) when (ex.InnerException is AddressInUseException)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine($"  Could not start: {ex.Message}");
    Console.Error.WriteLine("  Job Tracker may already be running; if so, just open it in your browser.");
    Console.Error.WriteLine("  Otherwise start it on another port, for example:  JobTracker --urls http://localhost:5200");
    Console.Error.WriteLine();
    if (!Console.IsInputRedirected)
    {
        Console.Error.WriteLine("  Press Enter to close this window.");
        Console.ReadLine();
    }
    return 1;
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
    builder.Services.AddSingleton(new AiSettingsStore(dataDir));
    builder.Services.AddJobTrackerMcp().WithStdioServerTransport();

    var host = builder.Build();
    using (var scope = host.Services.CreateScope())
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
    await host.RunAsync();
    return 0;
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

static bool IsTime(string? s) => TimeOnly.TryParseExact(s, "HH:mm", out _);

