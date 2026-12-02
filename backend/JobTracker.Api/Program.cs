using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.AspNetCore.Connections;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

const string DefaultUrl = "http://localhost:5100";

// Settings and the web pages (wwwroot) are found next to the program,
// whichever folder it is started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

// SQLite: the whole database is one file, data/jobs.db next to the program by default.
// Set DataDirectory (appsettings.json, environment variable or --DataDirectory=...) to
// keep it elsewhere; a relative path is taken from the folder the program is started in.
var dataDir = builder.Configuration["DataDirectory"] is { Length: > 0 } configuredDir
    ? Path.GetFullPath(configuredDir)
    : Path.Combine(AppContext.BaseDirectory, "data");
Directory.CreateDirectory(dataDir);
var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = Path.Combine(dataDir, "jobs.db"),
}.ToString();

builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));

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

var app = builder.Build();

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
    if (Validate(input) is { } errors) return Results.ValidationProblem(errors);

    var job = new Job();
    Apply(job, input);
    db.Jobs.Add(job);
    await db.SaveChangesAsync();
    return Results.Created($"/api/jobs/{job.Id}", job);
});

api.MapPut("/jobs/{id:guid}", async (Guid id, JobInput input, AppDbContext db) =>
{
    if (Validate(input) is { } errors) return Results.ValidationProblem(errors);

    var job = await db.Jobs.FindAsync(id);
    if (job is null) return Results.NotFound();

    Apply(job, input);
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

static Dictionary<string, string[]>? Validate(JobInput i) =>
    string.IsNullOrWhiteSpace(i.Company) && string.IsNullOrWhiteSpace(i.Role)
        ? new() { ["company"] = ["Company or role is required."] }
        : null;

static bool IsTime(string? s) => TimeOnly.TryParseExact(s, "HH:mm", out _);

static void Apply(Job job, JobInput i)
{
    job.Company = i.Company?.Trim() ?? "";
    job.Role = i.Role?.Trim() ?? "";
    job.Status = i.Status;
    job.Applied = i.Applied;
    job.NextStep = Clean(i.NextStep);
    job.NextDate = i.NextDate;
    job.Url = Clean(i.Url);
    job.Notes = i.Notes;
    job.Location = Clean(i.Location);
    job.CarMin = i.CarMin;
    job.CarMax = i.CarMax;
    job.CarNote = Clean(i.CarNote);
    job.TransitMin = i.TransitMin;
    job.TransitMax = i.TransitMax;
    job.TransitNote = Clean(i.TransitNote);
    job.UpdatedUtc = DateTime.UtcNow;
}

static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
