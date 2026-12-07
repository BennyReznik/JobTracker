using System.Text.Json;

namespace JobTracker.Api.Chat;

/// <summary>
/// An AI command-line tool the chat can run in the background, on the plan the user already has.
/// Each message starts the tool once with the message on stdin; the tool talks to the tracker through /mcp.
/// </summary>
public interface IChatAgent
{
    /// <summary>"claude" or "copilot": what the page sends.</summary>
    string Id { get; }
    string Name { get; }
    /// <summary>How to install it and sign in, shown when it isn't found or isn't signed in.</summary>
    string[] SetupSteps { get; }

    /// <summary>The program, or null if it isn't installed.</summary>
    string? FindProgram();

    /// <summary>Writes any files the run needs into <paramref name="workDir"/> and returns the arguments.</summary>
    List<string> Arguments(string workDir, string connectorUrl, string sessionId, bool continuing);

    /// <summary>The text sent on stdin. Agents without a system-prompt option get the page's context on the first message.</summary>
    string Prompt(string message, bool continuing);

    IChatStreamReader NewReader(string sessionId);
}

public static class ChatAgents
{
    internal const string PagePrompt = """
        You are the assistant inside the Job Tracker web page, in its chat window. The user types or pastes here:
        job links, job descriptions, news about their applications, and questions about their search.
        Use the job-tracker tools for everything about their jobs, resume and profile, and web fetch/search for job pages
        and company research. The job list on the page refreshes by itself after you add or update a job.
        Write short answers in Markdown (short paragraphs, lists and small tables are fine).
        """;

    public static IChatAgent[] All(IConfiguration config) =>
    [
        new ClaudeCodeAgent(config["Chat:ClaudePath"]),
        new CopilotAgent(config["Chat:CopilotPath"]),
    ];

    internal static string WriteMcpConfig(string workDir, string fileName, object server)
    {
        var path = Path.Combine(workDir, fileName);
        File.WriteAllText(path, JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["job-tracker"] = server } }));
        return path;
    }

    /// <summary>The configured path if set (and present), else the first candidate that exists.</summary>
    internal static string? Find(string? configured, IEnumerable<string> candidates)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? configured : null;
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>The program's names in every folder on the PATH.</summary>
    internal static IEnumerable<string> OnPath(params string[] names) =>
        from dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        from name in names
        select Path.Combine(dir.Trim('"'), name);

    internal static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}

/// <summary>Anthropic's Claude Code (`claude`), on the user's Claude plan.</summary>
public sealed class ClaudeCodeAgent(string? configuredPath = null) : IChatAgent
{
    public string Id => "claude";
    public string Name => "Claude Code";
    public string[] SetupSteps =>
    [
        "Install Claude Code from https://claude.com/claude-code.",
        "Open a terminal, run `claude` and sign in with your Claude account.",
    ];

    /// <summary>Tools it may use: this tracker, and reading/searching the web. No files, no commands.</summary>
    private static readonly string[] AllowedTools = ["mcp__job-tracker", "WebFetch", "WebSearch"];

    public string? FindProgram()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : new[] { "claude" };
        var home = ChatAgents.Home;
        var candidates = ChatAgents.OnPath(names)
            .Concat(names.Select(n => Path.Combine(home, ".local", "bin", n)))       // the native installer
            .Concat(names.Select(n => Path.Combine(home, ".claude", "local", n)))    // older local installs
            .Concat(OperatingSystem.IsWindows()
                ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd")]
                : ["/usr/local/bin/claude", "/opt/homebrew/bin/claude"]);
        return ChatAgents.Find(configuredPath, candidates);
    }

    public List<string> Arguments(string workDir, string connectorUrl, string sessionId, bool continuing)
    {
        var mcpConfig = ChatAgents.WriteMcpConfig(workDir, "claude-mcp.json", new { type = "http", url = connectorUrl });
        // In a file rather than on the command line: npm installs start claude through a .cmd script,
        // which mangles line breaks and quotes in arguments.
        var promptFile = Path.Combine(workDir, "page-prompt.md");
        File.WriteAllText(promptFile, ChatAgents.PagePrompt);
        return CommandLine(mcpConfig, promptFile, sessionId, continuing);
    }

    public static List<string> CommandLine(string mcpConfigFile, string promptFile, string sessionId, bool continuing) =>
    [
        "-p",
        "--output-format", "stream-json",
        "--verbose",
        "--include-partial-messages",
        "--mcp-config", mcpConfigFile,
        "--strict-mcp-config",
        "--tools", "WebFetch,WebSearch",
        "--append-system-prompt-file", promptFile,
        // A new conversation gets this id; later messages continue it.
        .. continuing ? new[] { "--resume", sessionId } : ["--session-id", sessionId],
        "--allowedTools", .. AllowedTools,
    ];

    public string Prompt(string message, bool continuing) => message;

    public IChatStreamReader NewReader(string sessionId) => new ClaudeStreamReader();
}

/// <summary>
/// GitHub's Copilot CLI (`copilot`), on the user's Copilot plan. Options from GitHub's command reference:
/// https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-command-reference
/// </summary>
public sealed class CopilotAgent(string? configuredPath = null) : IChatAgent
{
    public string Id => "copilot";
    public string Name => "GitHub Copilot";
    public string[] SetupSteps =>
    [
        OperatingSystem.IsWindows()
            ? "Install the GitHub Copilot CLI: `winget install GitHub.Copilot` (or `npm install -g @github/copilot`)."
            : "Install the GitHub Copilot CLI: `brew install copilot-cli` (or `npm install -g @github/copilot`).",
        "Open a terminal, run `copilot login` and sign in with your GitHub account (it needs a Copilot plan).",
    ];

    public string? FindProgram()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "copilot.exe", "copilot.cmd" } : new[] { "copilot" };
        var candidates = ChatAgents.OnPath(names)
            .Concat(OperatingSystem.IsWindows()
                ?
                [
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "copilot.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "copilot.cmd"),
                ]
                : ["/usr/local/bin/copilot", "/opt/homebrew/bin/copilot", Path.Combine(ChatAgents.Home, ".local", "bin", "copilot")]);
        return ChatAgents.Find(configuredPath, candidates);
    }

    public List<string> Arguments(string workDir, string connectorUrl, string sessionId, bool continuing)
    {
        var mcpConfig = ChatAgents.WriteMcpConfig(workDir, "copilot-mcp.json",
            new { type = "http", url = connectorUrl, tools = new[] { "*" } });
        return CommandLine(mcpConfig, sessionId);
    }

    public static List<string> CommandLine(string mcpConfigFile, string sessionId) =>
    [
        // The message comes on stdin (no -p), so it never meets a command line.
        "--output-format=json",
        "--stream=on",
        "--no-ask-user",
        // The same id starts the conversation and continues it.
        $"--session-id={sessionId}",
        // Only this tracker and reading web pages: no built-in GitHub tools, no shell, no file changes.
        "--disable-builtin-mcps",
        $"--additional-mcp-config=@{mcpConfigFile}",
        "--allow-tool=job-tracker",
        "--allow-tool=url",
        "--allow-all-urls",
        "--deny-tool=shell",
        "--deny-tool=write",
    ];

    // No system-prompt option: the page's context goes with the first message.
    public string Prompt(string message, bool continuing) =>
        continuing ? message : $"{ChatAgents.PagePrompt}\n---\n\n{message}";

    public IChatStreamReader NewReader(string sessionId) => new CopilotStreamReader(sessionId);
}
