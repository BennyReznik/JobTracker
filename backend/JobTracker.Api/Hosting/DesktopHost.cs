using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace JobTracker.Api.Hosting;

/// <summary>
/// Running as a program on the user's computer: logging, choosing a free port, saying where it runs,
/// opening the browser, and explaining in the window why it couldn't start.
/// </summary>
public static class DesktopHost
{
    /// <summary>
    /// Warnings and errors from every part of the app, plus its own start and stop lines, also go to
    /// data/logs/jobtracker-yyyy-MM-dd.log (see FileLoggerProvider.cs). The console output stays as it is.
    /// Not the Windows event log (on by default): it can fail while the program is closing after an error,
    /// which turned a clear "can't start" message into a crash.
    /// </summary>
    public static void AddLogging(ILoggingBuilder logging, string dataDir)
    {
        logging.ClearProviders();
        logging.AddConsole();
        AddLogFiles(logging, dataDir);
    }

    public static void AddLogFiles(ILoggingBuilder logging, string dataDir) =>
        logging.AddProvider(new FileLoggerProvider(Path.Combine(dataDir, "logs")));

    public static ILogger AppLog(IServiceProvider services) =>
        services.GetRequiredService<ILoggerFactory>().CreateLogger(FileLoggerProvider.AppCategory);

    public static void LogCrashes(ILogger log)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            TryLog(() => log.LogCritical(e.ExceptionObject as Exception, "Unhandled error; the program is closing"));
        TaskScheduler.UnobservedTaskException += (_, e) =>
            TryLog(() => log.LogError(e.Exception, "Unhandled error in a background task"));
    }

    /// <summary>Logging an error must never cause a second one (for example while the program is closing).</summary>
    public static void TryLog(Action write)
    {
        try { write(); }
        catch { /* nothing more we can do; the message is still shown in the window */ }
    }

    /// <summary>
    /// Listen on http://localhost:5100 unless an address was given (--urls, ASPNETCORE_URLS, ...).
    /// If 5100 is taken (Job Tracker in Docker, or another program), use the next free port.
    /// Returns a note to show when it had to pick another port.
    /// </summary>
    public static string? ChooseAddress(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var addressConfigured =
            !string.IsNullOrEmpty(config["urls"]) ||
            !string.IsNullOrEmpty(config["http_ports"]) ||
            !string.IsNullOrEmpty(config["https_ports"]) ||
            config.GetSection("Kestrel:Endpoints").Exists();
        if (addressConfigured) return null;

        var defaultUrl = AppEnvironment.DefaultUrl;
        var url = FirstFreeUrl(defaultUrl);
        builder.WebHost.UseUrls(url);
        return url == defaultUrl
            ? null
            : $"Port {new Uri(defaultUrl).Port} is in use (by Job Tracker in Docker, another copy, or another program), so this one runs on port {new Uri(url).Port}.";
    }

    /// <summary>Once started: log where it runs and, for the downloaded program, say so in the window and open the browser.</summary>
    public static void AnnounceWhenStarted(WebApplication app, AppEnvironment env, string? portNote, ILogger log)
    {
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var url = (app.Urls.FirstOrDefault() ?? AppEnvironment.DefaultUrl)
                .Replace("://[::]", "://localhost")
                .Replace("://0.0.0.0", "://localhost")
                .Replace("://+", "://localhost")
                .Replace("://*", "://localhost");
            log.LogInformation("Job Tracker {Version} started at {Url}, data folder {DataDirectory}", AppInfo.Version, url, env.DataDirectory);
            if (portNote is not null) log.LogInformation("{PortNote}", portNote);
            if (DataFolder.CopiedFrom is { } from) log.LogInformation("Copied the data from an older copy of Job Tracker in {From}", from);
            if (env.Standalone)
            {
                Console.WriteLine();
                if (portNote is not null) Console.WriteLine($"  {portNote}");
                Console.WriteLine($"  Job Tracker is running at {url}");
                Console.WriteLine($"  Your data is in {env.DataDirectory}");
                if (DataFolder.CopiedFrom is { } copied)
                    Console.WriteLine($"  Your data from the older copy in {copied} was copied there. That copy is unchanged; you can delete it.");
                Console.WriteLine(app.Services.GetRequiredService<PageWatch>().Enabled
                    ? "  It stops when you close it in the browser (or close this window, or press Ctrl+C)."
                    : "  Close this window (or press Ctrl+C) to stop it.");
                Console.WriteLine();
                OpenInBrowser(url);
            }
        });
        app.Lifetime.ApplicationStopped.Register(() => log.LogInformation("Job Tracker {Version} stopped", AppInfo.Version));
    }

    /// <summary>Runs the app until it stops; if it can't start or stops with an error, says why in the window.</summary>
    public static async Task<int> RunAsync(WebApplication app, AppEnvironment env, ILogger log)
    {
        try
        {
            await app.RunAsync();
            return 0;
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
                $"Details are in {Path.Combine(env.DataDirectory, "logs")}.");
        }
    }

    /// <summary>The program can't start: say why in the window, and keep it open so the message can be read.</summary>
    public static int StartFailed(params string[] lines)
    {
        Console.Error.WriteLine();
        foreach (var line in lines)
            Console.Error.WriteLine($"  {line}");
        Console.Error.WriteLine();
        if (!Console.IsInputRedirected && !AppEnvironment.IsInContainer)
        {
            Console.Error.WriteLine("  Press Enter to close this window.");
            Console.ReadLine();
        }
        return 1;
    }

    /// <summary>The default address, or the next free port after it (up to 20 tries) if something else uses it.</summary>
    private static string FirstFreeUrl(string defaultUrl)
    {
        var start = new Uri(defaultUrl).Port;
        for (var port = start; port < start + 20; port++)
            if (IsPortFree(port))
                return new UriBuilder(defaultUrl) { Port = port }.Uri.ToString().TrimEnd('/');
        return defaultUrl;   // all taken: try the default and explain if it fails
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static void OpenInBrowser(string url)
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
}
