using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JobTracker.Api.Connector;

/// <summary>
/// Adds the Job Tracker connector to the settings of an AI app the user already has
/// ("JobTracker setup &lt;tool&gt;" or the "Set it up for me" button). An existing settings
/// file is backed up first and only the "job-tracker" entry is added or replaced;
/// everything else in it is kept.
/// </summary>
public static class AiToolSetup
{
    public const string ServerName = "job-tracker";

    public record Result(bool Ok, string Message);

    public record Tool(string Id, string Name);

    public static readonly Tool[] Tools =
    [
        new("claude-desktop", "Claude Desktop"),
        new("claude-code", "Claude Code"),
        new("cursor", "Cursor"),
        new("vscode", "VS Code (Copilot)"),
        new("gemini", "Gemini CLI"),
        new("codex", "Codex"),
    ];

    /// <param name="tool">One of <see cref="Tools"/>.</param>
    /// <param name="url">The connector's address, e.g. http://localhost:5100/mcp.</param>
    /// <param name="exe">This program, for AI apps that start it themselves.</param>
    public static Result Run(string tool, string url, string exe)
    {
        try
        {
            var home = Folder(Environment.SpecialFolder.UserProfile);
            return tool switch
            {
                "claude-desktop" => ClaudeDesktop(exe),
                "claude-code" => ClaudeCode(url),
                "cursor" => Done(MergeJson(Path.Combine(home, ".cursor", "mcp.json"), "mcpServers",
                    new JsonObject { ["url"] = url }),
                    "Keep Job Tracker running while you use it in Cursor."),
                "vscode" => Done(MergeJson(Path.Combine(AppSettingsDir("Code"), "User", "mcp.json"), "servers",
                    new JsonObject { ["type"] = "http", ["url"] = url }),
                    "In Copilot Chat, switch to Agent mode. Keep Job Tracker running while you use it."),
                "gemini" => Done(MergeJson(Path.Combine(home, ".gemini", "settings.json"), "mcpServers",
                    new JsonObject { ["httpUrl"] = url }),
                    "Start a new Gemini CLI session. Keep Job Tracker running while you use it."),
                "codex" => Codex(Path.Combine(home, ".codex", "config.toml"), exe),
                _ => new(false, $"Unknown AI app \"{tool}\". Choose one of: {string.Join(", ", Tools.Select(t => t.Id))}."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, $"Couldn't change the settings: {ex.Message}");
        }
    }

    // ---- the apps ------------------------------------------------------------

    private static Result ClaudeDesktop(string exe)
    {
        var entry = StdioEntry(exe);
        var dirs = new List<string> { Path.Combine(AppSettingsDir("Claude")) };
        // The Microsoft Store version of Claude Desktop keeps its settings inside its package folder.
        if (OperatingSystem.IsWindows())
        {
            var packages = Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (Directory.Exists(packages))
                dirs.AddRange(Directory.EnumerateDirectories(packages, "Claude_*")
                    .Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude"))
                    .Where(Directory.Exists));
        }
        var results = dirs.Select(d => MergeJson(Path.Combine(d, "claude_desktop_config.json"), "mcpServers", entry.DeepClone().AsObject())).ToList();
        var ok = results.All(r => r.Ok);
        return new(ok, string.Join("\n", results.Select(r => r.Message)) +
            (ok ? "\nQuit Claude Desktop completely (also from the system tray or menu bar) and open it again." : ""));
    }

    private static Result ClaudeCode(string url)
    {
        // Claude Code keeps its settings itself; its own command adds the server to them.
        string[] add = ["mcp", "add", "--transport", "http", "--scope", "user", ServerName, url];
        var manual = $"claude {string.Join(' ', add)}";
        Run("claude", ["mcp", "remove", "--scope", "user", ServerName], out _); // replace an older entry, if any
        var exit = Run("claude", add, out var output);
        return exit switch
        {
            null => new(false, $"Claude Code wasn't found on this computer. Install it, then run:\n{manual}"),
            0 => new(true, $"Added job-tracker to Claude Code (for all your projects).\nStart a new Claude Code session. Keep Job Tracker running while you use it."),
            _ => new(false, $"Claude Code said: {output.Trim()}\nYou can run this yourself:\n{manual}"),
        };
    }

    private static Result Codex(string path, string exe)
    {
        var (command, args) = StdioCommand(exe);
        var header = $"[mcp_servers.{ServerName}]";
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        var block = $"{header}\ncommand = {TomlString(command)}\nargs = [{string.Join(", ", args.Select(TomlString))}]\n";
        if (existing.Contains(block))
            return new(true, $"{path} is already set up.");
        if (existing.Contains(header))
            return new(true, $"{path} already has a {header} section, so it was left as it is.\nIf it points to an old copy of Job Tracker, replace that section with:\n{block}");

        var backup = Backup(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var separator = existing.Length == 0 || existing.EndsWith('\n') ? (existing.Length == 0 ? "" : "\n") : "\n\n";
        File.AppendAllText(path, separator + block);
        return Done(new(true, $"Added job-tracker to {path}{BackupNote(backup)}"), "Start a new Codex session.");
    }

    // ---- helpers ---------------------------------------------------------------

    /// <summary>
    /// A TOML string for a path or argument. Uses a literal string ('C:\path', no escaping needed for
    /// Windows backslashes) unless the text contains an apostrophe or a line break, e.g. C:\Users\O'Brien:
    /// then a basic string with \ and " escaped.
    /// </summary>
    internal static string TomlString(string value)
    {
        if (!value.Contains('\'') && !value.Any(char.IsControl)) return $"'{value}'";
        var sb = new System.Text.StringBuilder("\"");
        foreach (var c in value)
        {
            sb.Append(c switch
            {
                '\\' => @"\\",
                '"' => "\\\"",
                '\n' => @"\n",
                '\r' => @"\r",
                '\t' => @"\t",
                _ when char.IsControl(c) => $"\\u{(int)c:X4}",
                _ => c.ToString(),
            });
        }
        return sb.Append('"').ToString();
    }

    /// <summary>Adds or replaces mcpServers.job-tracker (or servers.job-tracker) in a JSON settings file.</summary>
    internal static Result MergeJson(string path, string section, JsonObject entry)
    {
        JsonObject root;
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        if (string.IsNullOrWhiteSpace(text))
        {
            root = new JsonObject();
        }
        else
        {
            try
            {
                root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                }) as JsonObject ?? throw new JsonException();
            }
            catch (JsonException)
            {
                return new(false, $"{path} isn't valid JSON, so it was left as it is. Fix it or add the settings by hand.");
            }
        }

        if (root[section] is not JsonObject servers)
        {
            if (root[section] is not null)
                return new(false, $"\"{section}\" in {path} isn't what was expected, so the file was left as it is.");
            servers = new JsonObject();
            root[section] = servers;
        }

        var old = servers[ServerName];
        if (old is not null && JsonNode.DeepEquals(old, entry))
            return new(true, $"{path} is already set up.");

        servers[ServerName] = entry;
        var backup = Backup(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
        return new(true, $"{(old is null ? "Added job-tracker to" : "Updated job-tracker in")} {path}{BackupNote(backup)}");
    }

    /// <summary>A user folder such as the home folder. Never empty, so a settings file can't land in the current folder.</summary>
    private static string Folder(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        return Path.IsPathRooted(path) ? path : throw new IOException($"can't find your {folder} folder.");
    }

    private static Result Done(Result r, string next) => r.Ok ? r with { Message = r.Message + "\n" + next } : r;

    private static string? Backup(string path)
    {
        if (!File.Exists(path)) return null;
        var backup = $"{path}.backup-{DateTime.Now:yyyyMMdd-HHmmss}";
        File.Copy(path, backup, overwrite: true);
        return backup;
    }

    private static string BackupNote(string? backup) => backup is null ? "." : $" (the old file was saved as {backup}).";

    private static JsonObject StdioEntry(string exe)
    {
        var (command, args) = StdioCommand(exe);
        return new JsonObject { ["command"] = command, ["args"] = new JsonArray(args.Select(a => (JsonNode)a!).ToArray()) };
    }

    /// <summary>How an AI app starts the connector: "JobTracker mcp" (or "dotnet JobTracker.dll mcp").</summary>
    public static (string Command, string[] Args) StdioCommand(string exe) =>
        Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? (exe, [typeof(AiToolSetup).Assembly.Location, "mcp"])
            : (exe, ["mcp"]);

    /// <summary>Where desktop apps keep their settings: %APPDATA%, ~/Library/Application Support or ~/.config.</summary>
    private static string AppSettingsDir(string app)
    {
        var home = Folder(Environment.SpecialFolder.UserProfile);
        return OperatingSystem.IsWindows() ? Path.Combine(Folder(Environment.SpecialFolder.ApplicationData), app)
            : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Application Support", app)
            : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(home, ".config"), app);
    }

    /// <summary>Runs a command; null when it isn't installed.</summary>
    private static int? Run(string file, string[] args, out string output)
    {
        output = "";
        // On Windows "claude" may be claude.exe or an npm claude.cmd; cmd finds either.
        var candidates = OperatingSystem.IsWindows()
            ? new[] { (file, args), ("cmd.exe", new[] { "/d", "/c", file }.Concat(args).ToArray()) }
            : new[] { (file, args) };
        foreach (var (f, a) in candidates)
        {
            try
            {
                var psi = new ProcessStartInfo(f) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in a) psi.ArgumentList.Add(arg);
                using var p = Process.Start(psi)!;
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60_000)) { p.Kill(true); output = "it didn't finish in time."; return -1; }
                output = stdout.Result + stderr.Result;
                // cmd.exe reports a missing command with exit code 9009.
                if (f == "cmd.exe" && p.ExitCode == 9009) return null;
                return p.ExitCode;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Not found; try the next way.
            }
        }
        return null;
    }
}
