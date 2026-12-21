using System.Text.Json;

namespace JobTracker.Evals;

/// <summary>
/// What the AI did while answering, from the record Claude Code keeps of each conversation. The chat only shows the names
/// of the tools; this also has what was sent to them. Null for other AI tools, and if the record isn't found.
/// </summary>
public sealed record Transcript(string Model, int AiCalls, int OutputTokens, ToolCall[] Tools)
{
    /// <summary>What went to the web: the addresses opened and the searches made.</summary>
    public string[] WebRequests => [.. Tools.Where(t => t.Name is "WebFetch" or "WebSearch").Select(t => t.Input)];

    /// <summary>Reads the conversation's record and deletes it, as the test conversations are of no use to the user.</summary>
    public static Transcript? Take(string? sessionId)
    {
        if (!Guid.TryParse(sessionId, out var id)) return null;
        var home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var projects = Path.Combine(home, "projects");
        if (!Directory.Exists(projects)) return null;
        var file = Directory.EnumerateDirectories(projects).Select(d => Path.Combine(d, $"{id}.jsonl")).FirstOrDefault(File.Exists);
        if (file is null) return null;
        var transcript = Parse(File.ReadLines(file));
        try
        {
            // Then the folder and its "memory" folder. Not recursive: that fails, and keeps them, if anything else is in there.
            File.Delete(file);
            var folder = Path.GetDirectoryName(file)!;
            if (Directory.Exists(Path.Combine(folder, "memory"))) Directory.Delete(Path.Combine(folder, "memory"));
            Directory.Delete(folder);
        }
        catch (IOException) { }
        return transcript;
    }

    public static Transcript Parse(IEnumerable<string> lines)
    {
        var model = "unknown";
        var tokens = new Dictionary<string, int>();   // by message: a message has a line for each of its parts
        var tools = new List<ToolCall>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "assistant") continue;
            var message = root.GetProperty("message");
            if (message.TryGetProperty("model", out var m) && m.GetString() is { } name and not "<synthetic>") model = name;
            if (message.TryGetProperty("id", out var id) && message.TryGetProperty("usage", out var usage)
                && usage.TryGetProperty("output_tokens", out var output))
                tokens[id.GetString()!] = Math.Max(tokens.GetValueOrDefault(id.GetString()!), output.GetInt32());
            if (message.GetProperty("content") is { ValueKind: JsonValueKind.Array } content)
                foreach (var part in content.EnumerateArray())
                    if (part.GetProperty("type").GetString() == "tool_use")
                        tools.Add(new(part.GetProperty("name").GetString()!, part.GetProperty("input").GetRawText()));
        }
        return new(model, tokens.Count, tokens.Values.Sum(), [.. tools]);
    }
}

public sealed record ToolCall(string Name, string Input);
