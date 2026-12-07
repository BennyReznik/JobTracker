using System.Text.Json;

namespace JobTracker.Api.Ai;

/// <summary>What the chat window receives while the AI answers (sent to the page as server-sent events).</summary>
public abstract record ChatEvent(string Type)
{
    /// <summary>More of the reply's text.</summary>
    public sealed record Text(string Value) : ChatEvent("text");

    /// <summary>The AI is using a tool. <paramref name="Changes"/> means the job list may have changed.</summary>
    public sealed record Tool(string Name, string Label, bool Changes) : ChatEvent("tool");

    /// <summary>The reply is complete. Send <paramref name="SessionId"/> back to continue the conversation.</summary>
    public sealed record Done(string? SessionId) : ChatEvent("done");

    /// <summary>Something went wrong. <paramref name="Code"/> lets the page show setup help (not-installed, not-signed-in).</summary>
    public sealed record Error(string Message, string Code = "failed") : ChatEvent("error");
}

/// <summary>
/// Reads the JSON lines that `claude -p --output-format stream-json --include-partial-messages` prints
/// and turns them into chat events.
/// </summary>
public sealed class ChatStreamReader
{
    private const string TrackerTools = "mcp__job-tracker__";

    public string? SessionId { get; private set; }
    public bool Finished { get; private set; }

    public IEnumerable<ChatEvent> Read(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) yield break;
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement; }
        catch (JsonException) { yield break; }   // not one of its JSON lines (e.g. a warning)

        if (Str(root, "session_id") is { } session) SessionId = session;

        switch (Str(root, "type"))
        {
            case "system" when Str(root, "subtype") == "init":
                if (root.TryGetProperty("mcp_servers", out var servers) && servers.ValueKind == JsonValueKind.Array
                    && servers.EnumerateArray().Any(s => Str(s, "name") == "job-tracker" && Str(s, "status") is "failed"))
                    yield return new ChatEvent.Error("The AI couldn't reach Job Tracker's connector. Restart Job Tracker and try again.");
                break;

            case "stream_event" when root.TryGetProperty("event", out var ev):
                var kind = Str(ev, "type");
                if (kind == "content_block_delta" && ev.TryGetProperty("delta", out var delta)
                    && Str(delta, "type") == "text_delta" && Str(delta, "text") is { Length: > 0 } text)
                    yield return new ChatEvent.Text(text);
                else if (kind == "content_block_start" && ev.TryGetProperty("content_block", out var block)
                    && Str(block, "type") is "tool_use" or "server_tool_use" && Str(block, "name") is { } tool)
                    yield return Describe(tool);
                break;

            case "result":
                Finished = true;
                var resultText = Str(root, "result") ?? "";
                if (IsNotSignedIn(resultText))
                    yield return NotSignedIn;
                else if (root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True)
                    yield return new ChatEvent.Error(resultText.Length > 0 ? resultText : "The AI stopped with an error.");
                else
                    yield return new ChatEvent.Done(SessionId);
                break;
        }
    }

    public static readonly ChatEvent.Error NotSignedIn = new(
        "Claude Code isn't signed in on this computer. Open a terminal, run claude, and sign in once; then send your message again.",
        "not-signed-in");

    public static bool IsNotSignedIn(string text) =>
        text.Contains("Not logged in", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Please run /login", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Invalid API key", StringComparison.OrdinalIgnoreCase);

    /// <summary>A short label for the tool the AI is using, shown in the chat while it works.</summary>
    public static ChatEvent.Tool Describe(string tool)
    {
        var name = tool.StartsWith(TrackerTools, StringComparison.Ordinal) ? tool[TrackerTools.Length..] : tool;
        return name switch
        {
            "add_job" => new(name, "Adding the job to your tracker", true),
            "update_job" => new(name, "Updating the job", true),
            "list_jobs" => new(name, "Looking at your jobs", false),
            "get_job" => new(name, "Reading the job", false),
            "get_profile" => new(name, "Reading about you", false),
            "get_resume" => new(name, "Reading your resume", false),
            "WebFetch" or "web_fetch" => new(name, "Reading the page", false),
            "WebSearch" or "web_search" => new(name, "Searching the web", false),
            _ => new(name, "Working", false),
        };
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
