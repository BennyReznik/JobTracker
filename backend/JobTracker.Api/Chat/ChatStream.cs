using System.Text.Json;

namespace JobTracker.Api.Chat;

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

/// <summary>Turns one agent's output, line by line, into chat events.</summary>
public interface IChatStreamReader
{
    /// <summary>True once the agent reported the end of its reply (success or error).</summary>
    bool Finished { get; }
    IEnumerable<ChatEvent> Read(string line);
}

/// <summary>Shared wording for the chat events.</summary>
public static class ChatText
{
    public static ChatEvent.Error NotSignedIn(IChatAgent agent) => new(
        $"{agent.Name} isn't signed in on this computer. {agent.SetupSteps.Last()} Then send your message again.",
        "not-signed-in");

    public static bool IsNotSignedIn(string text) =>
        text.Contains("Not logged in", StringComparison.OrdinalIgnoreCase)
        || text.Contains("/login", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Authentication required", StringComparison.OrdinalIgnoreCase)
        || text.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Invalid API key", StringComparison.OrdinalIgnoreCase);

    /// <summary>A short label for the tool the AI is using, shown in the chat while it works.</summary>
    public static ChatEvent.Tool Describe(string tool)
    {
        // Claude Code: mcp__job-tracker__add_job. Copilot: job-tracker-add_job or job-tracker/add_job.
        var name = tool;
        foreach (var prefix in new[] { "mcp__job-tracker__", "job-tracker-", "job-tracker/", "job-tracker__" })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) name = name[prefix.Length..];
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

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    internal static JsonElement? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try { return JsonDocument.Parse(line).RootElement; }
        catch (JsonException) { return null; }   // not one of its JSON lines (e.g. a warning)
    }
}

/// <summary>
/// Reads `claude -p --output-format stream-json --include-partial-messages`.
/// </summary>
public sealed class ClaudeStreamReader : IChatStreamReader
{
    private static readonly ClaudeCodeAgent Agent = new();
    /// <summary>Text pieces seen since the current message started, and in the whole reply.</summary>
    private bool _streamedInMessage, _sentText;

    public string? SessionId { get; private set; }
    public bool Finished { get; private set; }

    public IEnumerable<ChatEvent> Read(string line)
    {
        foreach (var ev in ReadLine(line))
        {
            if (ev is ChatEvent.Text) _sentText = true;
            yield return ev;
        }
    }

    private IEnumerable<ChatEvent> ReadLine(string line)
    {
        if (ChatText.Parse(line) is not { } root) yield break;
        if (ChatText.Str(root, "session_id") is { } session) SessionId = session;

        switch (ChatText.Str(root, "type"))
        {
            // The whole message. Usually its text already came in pieces, but not always: then show it whole.
            case "assistant" when !_streamedInMessage && root.TryGetProperty("message", out var message)
                && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array:
                foreach (var block in content.EnumerateArray())
                    if (ChatText.Str(block, "type") == "text" && ChatText.Str(block, "text") is { Length: > 0 } whole)
                        yield return new ChatEvent.Text(whole);
                break;

            case "system" when ChatText.Str(root, "subtype") == "init":
                if (root.TryGetProperty("mcp_servers", out var servers) && servers.ValueKind == JsonValueKind.Array
                    && servers.EnumerateArray().Any(s => ChatText.Str(s, "name") == "job-tracker" && ChatText.Str(s, "status") is "failed"))
                    yield return new ChatEvent.Error("The AI couldn't reach Job Tracker's connector. Restart Job Tracker and try again.");
                break;

            case "stream_event" when root.TryGetProperty("event", out var ev):
                var kind = ChatText.Str(ev, "type");
                if (kind == "message_start")
                    _streamedInMessage = false;
                else if (kind == "content_block_delta" && ev.TryGetProperty("delta", out var delta)
                    && ChatText.Str(delta, "type") == "text_delta" && ChatText.Str(delta, "text") is { Length: > 0 } text)
                {
                    _streamedInMessage = true;
                    yield return new ChatEvent.Text(text);
                }
                else if (kind == "content_block_start" && ev.TryGetProperty("content_block", out var block)
                    && ChatText.Str(block, "type") is "tool_use" or "server_tool_use" && ChatText.Str(block, "name") is { } tool)
                    yield return ChatText.Describe(tool);
                break;

            case "result":
                Finished = true;
                var resultText = ChatText.Str(root, "result") ?? "";
                if (ChatText.IsNotSignedIn(resultText))
                    yield return ChatText.NotSignedIn(Agent);
                else if (root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True)
                    yield return new ChatEvent.Error(resultText.Length > 0 ? resultText : "The AI stopped with an error.");
                else
                {
                    if (!_sentText && resultText.Length > 0) yield return new ChatEvent.Text(resultText);   // last resort
                    yield return new ChatEvent.Done(SessionId);
                }
                break;
        }
    }
}

/// <summary>
/// Reads `copilot --output-format=json` (JSON lines). GitHub documents only some of its event types
/// (session.start, tool.execution_start, assistant.message, result), so this reader is lenient: it looks for
/// the fields in the event itself or in its "data" object, and treats any "...delta" event with text as more text.
/// </summary>
public sealed class CopilotStreamReader(string sessionId) : IChatStreamReader
{
    private static readonly CopilotAgent Agent = new();
    private bool _sawDelta;

    public bool Finished { get; private set; }

    public IEnumerable<ChatEvent> Read(string line)
    {
        if (ChatText.Parse(line) is not { } root) yield break;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;
        string? Field(string name) => ChatText.Str(data, name) ?? ChatText.Str(root, name);
        var type = ChatText.Str(root, "type") ?? "";

        if (type.EndsWith("delta", StringComparison.OrdinalIgnoreCase))
        {
            if ((Field("deltaContent") ?? Field("delta") ?? Field("content") ?? Field("text")) is { Length: > 0 } piece)
            {
                _sawDelta = true;
                yield return new ChatEvent.Text(piece);
            }
            yield break;
        }

        switch (type)
        {
            case "tool.execution_start":
                if ((Field("toolName") ?? Field("name")) is { } tool) yield return ChatText.Describe(tool);
                break;

            case "assistant.message":
                // The whole message: show it only if it didn't already arrive in pieces.
                if (!_sawDelta && Field("content") is { Length: > 0 } content) yield return new ChatEvent.Text(content);
                _sawDelta = false;
                break;

            case "result":
                Finished = true;
                var exitCode = data.TryGetProperty("exitCode", out var e) && e.TryGetInt32(out var code) ? code
                    : root.TryGetProperty("exitCode", out var e2) && e2.TryGetInt32(out var code2) ? code2 : 0;
                var error = Field("error") ?? Field("message") ?? "";
                if (exitCode == 0) yield return new ChatEvent.Done(sessionId);
                else if (ChatText.IsNotSignedIn(error)) yield return ChatText.NotSignedIn(Agent);
                else yield return new ChatEvent.Error(error.Length > 0 ? error : "GitHub Copilot stopped with an error.");
                break;

            default:
                if (type.Contains("error", StringComparison.OrdinalIgnoreCase) && (Field("message") ?? Field("error")) is { } message)
                    yield return ChatText.IsNotSignedIn(message) ? ChatText.NotSignedIn(Agent) : new ChatEvent.Error(message);
                break;
        }
    }
}
