using System.Globalization;
using System.Reflection;
using System.Text;

namespace JobTracker.Api.Logging;

/// <summary>
/// Writes warnings and errors (and the app's own start/stop lines) to
/// data/logs/jobtracker-yyyy-MM-dd.log, one file per day, keeping the last 14 days.
/// Each line is appended and the file closed right away, so nothing is lost when the
/// program exits, and the web app and the "mcp" command can share the same file.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    /// <summary>Category for the app's own lines; Information and above from it are written too.</summary>
    public const string AppCategory = "JobTracker";

    private const int KeepDays = 14;
    private readonly string _dir;
    private readonly Lock _lock = new();
    private DateOnly _cleanedOn;
    private bool _disabled;

    public FileLoggerProvider(string dir)
    {
        _dir = dir;
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Log files are off: can't create {dir} ({ex.Message})");
            _disabled = true;
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    private void Write(string category, LogLevel level, string message, Exception? exception)
    {
        if (_disabled) return;

        var now = DateTimeOffset.Now;
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(' ').Append(Label(level))
            .Append(' ').Append(category).Append(": ").Append(message)
            .AppendLine();
        if (exception is not null)
            line.AppendLine(exception.ToString());

        lock (_lock)
        {
            var today = DateOnly.FromDateTime(now.DateTime);
            try
            {
                if (_cleanedOn != today)
                {
                    _cleanedOn = today;
                    DeleteOldFiles(today);
                }
                var path = Path.Combine(_dir, $"jobtracker-{today:yyyy-MM-dd}.log");
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
                var bytes = Encoding.UTF8.GetBytes(line.ToString());
                stream.Write(bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never stop the app. The console still has the message.
            }
        }
    }

    private void DeleteOldFiles(DateOnly today)
    {
        var oldest = today.AddDays(-(KeepDays - 1));
        foreach (var file in Directory.EnumerateFiles(_dir, "jobtracker-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file)["jobtracker-".Length..];
            if (DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day < oldest)
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static string Label(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO ",
        LogLevel.Warning => "WARN ",
        LogLevel.Error => "ERROR",
        _ => "FATAL",
    };

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) =>
            level != LogLevel.None &&
            (level >= LogLevel.Warning || (level >= LogLevel.Information && category == AppCategory));

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            provider.Write(category, level, formatter(state, exception), exception);
        }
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
