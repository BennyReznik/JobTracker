using System.Reflection;

namespace JobTracker.Api.Hosting;

/// <summary>How and where this copy of Job Tracker runs, worked out once at startup.</summary>
/// <param name="DataDirectory">The folder with jobs.db, the resume, the logs and the chat's files.</param>
/// <param name="InContainer">Running in Docker: no browser to open, and the AI apps' settings are out of reach.</param>
/// <param name="Standalone">The downloaded program (not Docker, not development, OpenBrowser not turned off):
/// it prints where it runs, opens the browser and stops when its page is closed.</param>
public sealed record AppEnvironment(string DataDirectory, bool InContainer, bool Standalone)
{
    public const string DefaultUrl = "http://localhost:5100";

    public static bool IsInContainer => Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";

    public static AppEnvironment From(IConfiguration config, IHostEnvironment host) => new(
        DataDirectoryFrom(config),
        IsInContainer,
        !host.IsDevelopment() && !IsInContainer && config.GetValue("OpenBrowser", true));

    /// <summary>
    /// Documents\JobTracker (~/JobTracker on Mac and Linux) by default, so every version finds it (see DataFolder).
    /// Set DataDirectory (appsettings.json, environment variable or --DataDirectory=...) to keep it elsewhere; a
    /// relative path is taken from the folder the program is started in. Docker and development set it.
    /// </summary>
    public static string DataDirectoryFrom(IConfiguration config)
    {
        var dataDir = config["DataDirectory"] is { Length: > 0 } configured
            ? Path.GetFullPath(configured)
            : DataFolder.Prepare();
        Directory.CreateDirectory(dataDir);
        return dataDir;
    }
}

public static class AppInfo
{
    /// <summary>The program's version, e.g. "1.1.0".</summary>
    public static string Version { get; } =
        (typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? typeof(AppInfo).Assembly.GetName().Version?.ToString() ?? "?")
        .Split('+')[0];
}
