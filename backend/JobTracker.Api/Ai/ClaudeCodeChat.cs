using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace JobTracker.Api.Ai;

/// <summary>
/// The chat window inside Job Tracker. Each message runs the user's own Claude Code (`claude -p`) in the
/// background, connected to this app's /mcp connector and to the web, so it uses the plan they already
/// pay for and no API key is stored here. The reply is streamed back to the page.
/// </summary>
public sealed class ClaudeCodeChat(string dataDir, IConfiguration config, ILogger<ClaudeCodeChat> log)
{
    /// <summary>The longest one reply may take (reading a few pages and saving a job takes a minute or two).</summary>
    private static readonly TimeSpan MaxReply = TimeSpan.FromMinutes(10);

    /// <summary>Tools the AI may use: this tracker, and reading/searching the web. No files, no commands.</summary>
    private static readonly string[] AllowedTools = ["mcp__job-tracker", "WebFetch", "WebSearch"];

    internal const string PagePrompt = """
        You are the assistant inside the Job Tracker web page, in its chat window. The user types or pastes here:
        job links, job descriptions, news about their applications, and questions about their search.
        Use the job-tracker tools for everything about their jobs, resume and profile, and WebFetch/WebSearch for job pages
        and company research. The job list on the page refreshes by itself after you add or update a job.
        Write short answers in Markdown (short paragraphs, lists and small tables are fine).
        """;

    /// <summary>Where the Claude Code program is, or null if it isn't installed.</summary>
    public string? FindProgram() => ClaudeCodeLocator.Find(config["Chat:ClaudePath"]);

    public async Task RunAsync(string message, string? sessionId, string connectorUrl, Func<ChatEvent, Task> emit, CancellationToken ct)
    {
        if (FindProgram() is not { } program)
        {
            await emit(new ChatEvent.Error(
                "The chat uses Claude Code, which isn't installed on this computer. Install it from claude.com/claude-code, sign in once, then send your message again.",
                "not-installed"));
            return;
        }
        if (sessionId is not null && !Guid.TryParse(sessionId, out _)) sessionId = null;

        // An empty folder of its own, so the AI has no project files around it.
        var workDir = Path.Combine(dataDir, "chat");
        Directory.CreateDirectory(workDir);
        var mcpConfig = Path.Combine(workDir, "mcp.json");
        await File.WriteAllTextAsync(mcpConfig, JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object> { ["job-tracker"] = new { type = "http", url = connectorUrl } },
        }), ct);
        // In a file rather than on the command line: npm installs start claude through a .cmd script,
        // which mangles line breaks and quotes in arguments.
        var promptFile = Path.Combine(workDir, "page-prompt.md");
        await File.WriteAllTextAsync(promptFile, PagePrompt, ct);

        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in Arguments(mcpConfig, promptFile, sessionId)) psi.ArgumentList.Add(arg);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MaxReply);
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not start Claude Code at {Program}", program);
            await emit(new ChatEvent.Error($"Couldn't start Claude Code: {ex.Message}"));
            return;
        }

        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        var reader = new ChatStreamReader();
        try
        {
            // The message goes in on stdin, so its length and characters never meet a command line.
            await process.StandardInput.WriteAsync(message.AsMemory(), timeout.Token);
            process.StandardInput.Close();

            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                foreach (var ev in reader.Read(line))
                    await emit(ev);

            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            if (!ct.IsCancellationRequested)   // the page is still there: tell it why
                await emit(new ChatEvent.Error("The AI took too long to answer, so it was stopped. Try again."));
            return;
        }
        catch (IOException)
        {
            Stop(process);   // the page closed the connection
            return;
        }

        if (!reader.Finished)
        {
            var errorText = (await stderr).Trim();
            log.LogWarning("Claude Code ended without a reply (exit code {ExitCode}): {Error}", process.ExitCode, Tail(errorText));
            await emit(ChatStreamReader.IsNotSignedIn(errorText)
                ? ChatStreamReader.NotSignedIn
                : new ChatEvent.Error($"Claude Code stopped without answering{(errorText.Length > 0 ? $": {Tail(errorText)}" : ".")}"));
        }
    }

    internal static List<string> Arguments(string mcpConfigFile, string promptFile, string? sessionId)
    {
        List<string> args =
        [
            "-p",
            "--output-format", "stream-json",
            "--verbose",
            "--include-partial-messages",
            "--mcp-config", mcpConfigFile,
            "--strict-mcp-config",
            "--tools", "WebFetch,WebSearch",
            "--append-system-prompt-file", promptFile,
            "--allowedTools", .. AllowedTools,
        ];
        if (sessionId is not null) args.AddRange(["--resume", sessionId]);
        return args;
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already gone */ }
    }

    private static string Tail(string text) => text.Length <= 300 ? text : "…" + text[^300..];
}

/// <summary>Finds the Claude Code program: the configured path, the PATH, or the usual install folders.</summary>
public static class ClaudeCodeLocator
{
    public static string? Find(string? configured = null)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? configured : null;
        return Candidates().FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> Candidates()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : new[] { "claude" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in names)
                yield return Path.Combine(dir.Trim('"'), name);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var name in names)
        {
            yield return Path.Combine(home, ".local", "bin", name);            // the native installer
            yield return Path.Combine(home, ".claude", "local", name);         // older local installs
        }
        if (OperatingSystem.IsWindows())
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd");
        else
        {
            yield return "/usr/local/bin/claude";
            yield return "/opt/homebrew/bin/claude";
        }
    }
}
