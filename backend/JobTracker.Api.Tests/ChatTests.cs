using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobTracker.Api.Chat;

namespace JobTracker.Api.Tests;

public class ClaudeStreamReaderTests
{
    private static string Line(object value) => JsonSerializer.Serialize(value);
    private const string Session = "6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11";

    [Fact]
    public void Turns_Claude_Code_output_into_chat_events()
    {
        var reader = new ClaudeStreamReader();
        var lines = new[]
        {
            Line(new { type = "system", subtype = "init", session_id = Session, mcp_servers = new[] { new { name = "job-tracker", status = "connected" } } }),
            Line(new { type = "stream_event", @event = new { type = "content_block_delta", delta = new { type = "text_delta", text = "Looks " } } }),
            Line(new { type = "stream_event", @event = new { type = "content_block_start", content_block = new { type = "tool_use", name = "mcp__job-tracker__add_job" } } }),
            Line(new { type = "assistant", message = new { content = new[] { new { type = "text", text = "Looks " } } } }),  // repeats the deltas: ignored
            "not json at all",
            Line(new { type = "stream_event", @event = new { type = "content_block_delta", delta = new { type = "text_delta", text = "good." } } }),
            Line(new { type = "result", subtype = "success", is_error = false, result = "Looks good.", session_id = Session }),
        };

        Assert.Equal<ChatEvent>(
        [
            new ChatEvent.Text("Looks "),
            new ChatEvent.Tool("add_job", "Adding the job to your tracker", true),
            new ChatEvent.Text("good."),
            new ChatEvent.Done(Session),
        ], lines.SelectMany(reader.Read).ToList());
        Assert.True(reader.Finished);
    }

    [Fact]
    public void Shows_a_whole_message_when_its_text_did_not_come_in_pieces()
    {
        var reader = new ClaudeStreamReader();
        var lines = new[]
        {
            Line(new { type = "stream_event", @event = new { type = "message_start" } }),
            Line(new { type = "stream_event", @event = new { type = "content_block_start", content_block = new { type = "tool_use", name = "mcp__job-tracker__list_jobs" } } }),
            Line(new { type = "stream_event", @event = new { type = "message_start" } }),
            Line(new { type = "assistant", message = new { content = new object[] { new { type = "thinking", thinking = "" } } } }),
            Line(new { type = "assistant", message = new { content = new[] { new { type = "text", text = "**0.** None right now." } } } }),
            Line(new { type = "result", subtype = "success", is_error = false, result = "**0.** None right now.", session_id = Session }),
        };

        Assert.Equal<ChatEvent>(
        [
            new ChatEvent.Tool("list_jobs", "Looking at your jobs", false),
            new ChatEvent.Text("**0.** None right now."),
            new ChatEvent.Done(Session),
        ], lines.SelectMany(reader.Read).ToList());
    }

    [Fact]
    public void Shows_the_final_result_if_no_text_came_at_all()
    {
        var events = new ClaudeStreamReader()
            .Read(Line(new { type = "result", subtype = "success", is_error = false, result = "Done.", session_id = Session })).ToList();
        Assert.Equal<ChatEvent>([new ChatEvent.Text("Done."), new ChatEvent.Done(Session)], events);
    }

    [Fact]
    public void Says_how_to_sign_in_when_Claude_Code_is_not_signed_in()
    {
        var e = new ClaudeStreamReader().Read(Line(new { type = "result", subtype = "success", is_error = false, result = "Not logged in · Please run /login" })).Single();
        var error = Assert.IsType<ChatEvent.Error>(e);
        Assert.Equal("not-signed-in", error.Code);
        Assert.Contains("Claude Code", error.Message);
    }

    [Fact]
    public void Reports_errors_and_an_unreachable_connector()
    {
        var reader = new ClaudeStreamReader();
        var failed = reader.Read(Line(new { type = "system", subtype = "init", mcp_servers = new[] { new { name = "job-tracker", status = "failed" } } })).Single();
        Assert.Contains("connector", Assert.IsType<ChatEvent.Error>(failed).Message);

        var error = reader.Read(Line(new { type = "result", subtype = "error_during_execution", is_error = true, result = "Overloaded" })).Single();
        Assert.Equal("Overloaded", Assert.IsType<ChatEvent.Error>(error).Message);
    }
}

public class CopilotStreamReaderTests
{
    private static string Line(object value) => JsonSerializer.Serialize(value);
    private const string Session = "0b7d6a39-2a43-4a5e-9a3c-55e6d7f0c1a2";

    [Fact]
    public void Streams_text_pieces_and_tools_from_Copilot_JSON_lines()
    {
        var reader = new CopilotStreamReader(Session);
        var lines = new[]
        {
            Line(new { type = "session.start", data = new { sessionId = Session } }),
            Line(new { type = "tool.execution_start", data = new { toolCallId = "1", toolName = "job-tracker-update_job" } }),
            Line(new { type = "assistant.message_delta", data = new { deltaContent = "Marked " } }),
            Line(new { type = "assistant.message_delta", data = new { deltaContent = "as skipped." } }),
            Line(new { type = "assistant.message", data = new { content = "Marked as skipped." } }),   // already streamed: ignored
            Line(new { type = "result", sessionId = Session, exitCode = 0 }),
        };

        Assert.Equal<ChatEvent>(
        [
            new ChatEvent.Tool("update_job", "Updating the job", true),
            new ChatEvent.Text("Marked "),
            new ChatEvent.Text("as skipped."),
            new ChatEvent.Done(Session),
        ], lines.SelectMany(reader.Read).ToList());
        Assert.True(reader.Finished);
    }

    [Fact]
    public void Shows_whole_messages_when_Copilot_does_not_stream()
    {
        var reader = new CopilotStreamReader(Session);
        var events = new[]
        {
            Line(new { type = "tool.execution_start", toolName = "web_fetch" }),
            Line(new { type = "assistant.message", content = "Good fit." }),
            Line(new { type = "result", exitCode = 0 }),
        }.SelectMany(reader.Read).ToList();

        Assert.Equal<ChatEvent>([new ChatEvent.Tool("web_fetch", "Reading the page", false), new ChatEvent.Text("Good fit."), new ChatEvent.Done(Session)], events);
    }

    [Fact]
    public void Reports_errors_and_sign_in()
    {
        var reader = new CopilotStreamReader(Session);
        var signIn = reader.Read(Line(new { type = "session.error", data = new { message = "Authentication required. Please use /login" } })).Single();
        Assert.Equal("not-signed-in", Assert.IsType<ChatEvent.Error>(signIn).Code);

        var failed = reader.Read(Line(new { type = "result", exitCode = 1, error = "Rate limited" })).Single();
        Assert.Equal("Rate limited", Assert.IsType<ChatEvent.Error>(failed).Message);
    }
}

public class ChatAgentTests
{
    [Theory]
    [InlineData("mcp__job-tracker__update_job", "update_job", true)]
    [InlineData("job-tracker-add_job", "add_job", true)]
    [InlineData("mcp__job-tracker__list_jobs", "list_jobs", false)]
    [InlineData("WebFetch", "WebFetch", false)]
    [InlineData("something_new", "something_new", false)]
    public void Labels_tools_and_marks_the_ones_that_change_jobs(string tool, string name, bool changes)
    {
        var e = ChatText.Describe(tool);
        Assert.Equal(name, e.Name);
        Assert.Equal(changes, e.Changes);
        Assert.False(string.IsNullOrEmpty(e.Label));
    }

    [Fact]
    public void Claude_Code_gets_only_the_tracker_and_web_tools()
    {
        var args = ClaudeCodeAgent.CommandLine("/data/chat/mcp.json", "/data/chat/page-prompt.md", "6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11", continuing: false);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Equal("WebFetch,WebSearch", args[args.IndexOf("--tools") + 1]);
        Assert.Contains("mcp__job-tracker", args);
        Assert.Equal("6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11", args[args.IndexOf("--session-id") + 1]);
        Assert.DoesNotContain(args, a => a.Contains("dangerously", StringComparison.OrdinalIgnoreCase));

        var resumed = ClaudeCodeAgent.CommandLine("m.json", "p.md", "6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11", continuing: true);
        Assert.Equal("6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11", resumed[resumed.IndexOf("--resume") + 1]);
        Assert.DoesNotContain("--session-id", resumed);
    }

    [Fact]
    public void Copilot_gets_only_the_tracker_and_web_pages()
    {
        var args = CopilotAgent.CommandLine("/data/chat/copilot-mcp.json", "0b7d6a39-2a43-4a5e-9a3c-55e6d7f0c1a2");
        Assert.Contains("--disable-builtin-mcps", args);
        Assert.Contains("--additional-mcp-config=@/data/chat/copilot-mcp.json", args);
        Assert.Contains("--allow-tool=job-tracker", args);
        Assert.Contains("--deny-tool=shell", args);
        Assert.Contains("--deny-tool=write", args);
        Assert.Contains("--session-id=0b7d6a39-2a43-4a5e-9a3c-55e6d7f0c1a2", args);
        Assert.DoesNotContain(args, a => a is "--allow-all-tools" or "--allow-all" or "--yolo");
    }

    [Fact]
    public void Copilot_gets_the_page_context_with_the_first_message_only()
    {
        var copilot = new CopilotAgent();
        Assert.Contains("Job Tracker web page", copilot.Prompt("Hi", continuing: false));
        Assert.Equal("Hi", copilot.Prompt("Hi", continuing: true));
        Assert.Equal("Hi", new ClaudeCodeAgent().Prompt("Hi", continuing: false));   // Claude Code gets it as a system prompt
    }
}

public class ChatApiTests : IAsyncDisposable
{
    private readonly AppFactory _app = new();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>A stand-in for an AI tool: a shell script that prints what the real one would.</summary>
    private string Fake(string name, string script)
    {
        var path = _app.Data.File(name);
        File.WriteAllText(path, "#!/bin/sh\n" + script.Replace("\r\n", "\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static async Task<List<JsonObject>> Events(HttpResponseMessage response)
    {
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        return body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => JsonNode.Parse(block["data: ".Length..])!.AsObject())
            .ToList();
    }

    [Fact]
    public async Task Lists_the_agents_and_says_how_to_set_up_a_missing_one()
    {
        var http = _app.CreateClient();
        var status = (await http.GetFromJsonAsync<JsonObject>("/api/chat/status"))!;
        var agents = status["agents"]!.AsArray();
        Assert.Equal(["claude", "copilot"], agents.Select(a => (string?)a!["id"]));
        Assert.All(agents, a => Assert.False((bool)a!["installed"]!));
        Assert.All(agents, a => Assert.NotEmpty(a!["setupSteps"]!.AsArray()));

        var events = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "hi", agent = "copilot" }));
        var error = Assert.Single(events);
        Assert.Equal("not-installed", (string?)error["code"]);
        Assert.Contains("GitHub Copilot", (string?)error["message"]);
    }

    [Fact]
    public async Task An_empty_message_or_unknown_agent_is_refused()
    {
        var http = _app.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat", new { message = "  ", agent = "claude" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat", new { message = "hi", agent = "gpt-at-home" })).StatusCode);
    }

    [Fact]
    public async Task Claude_Code_streams_the_reply_and_continues_the_conversation()
    {
        if (OperatingSystem.IsWindows()) return;   // the stand-in is a shell script; runs in Docker and on GitHub
        // Echo the message (read from stdin) and whether it was asked to resume.
        _app.ClaudePath = Fake("fake-claude", """
            msg=$(cat)
            case "$*" in *--resume*) resumed=yes ;; *) resumed=no ;; esac
            sid=$(echo "$*" | sed -n 's/.*--\(session-id\|resume\) \([0-9a-f-]*\).*/\2/p')
            echo "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"$sid\",\"mcp_servers\":[{\"name\":\"job-tracker\",\"status\":\"connected\"}]}"
            printf '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"You said: %s (resumed: %s)"}}}\n' "$msg" "$resumed"
            echo '{"type":"stream_event","event":{"type":"content_block_start","content_block":{"type":"tool_use","name":"mcp__job-tracker__add_job"}}}'
            echo "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"session_id\":\"$sid\"}"
            """);
        var http = _app.CreateClient();
        var claude = (await http.GetFromJsonAsync<JsonObject>("/api/chat/status"))!["agents"]![0]!;
        Assert.True((bool)claude["installed"]!);

        var first = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "Add the Contoso job", agent = "claude" }));
        Assert.Equal(["text", "tool", "done"], first.Select(e => (string?)e["type"]));
        Assert.Equal("You said: Add the Contoso job (resumed: no)", (string?)first[0]["value"]);
        Assert.True((bool)first[1]["changes"]!);
        var session = (string?)first[2]["sessionId"];
        Assert.True(Guid.TryParse(session, out _));

        var second = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "Thanks", sessionId = session, agent = "claude" }));
        Assert.Equal("You said: Thanks (resumed: yes)", (string?)second[0]["value"]);
        Assert.Equal(session, (string?)second[^1]["sessionId"]);

        // The AI gets the connector's address and an empty folder of its own.
        var mcp = JsonNode.Parse(await File.ReadAllTextAsync(_app.Data.File("chat", "claude-mcp.json")))!;
        Assert.EndsWith("/mcp", (string?)mcp["mcpServers"]!["job-tracker"]!["url"]);
    }

    [Fact]
    public async Task Copilot_streams_the_reply_with_the_same_session_id_each_time()
    {
        if (OperatingSystem.IsWindows()) return;
        _app.CopilotPath = Fake("fake-copilot", """
            msg=$(cat | tail -n 1)
            sid=$(echo "$*" | sed -n 's/.*--session-id=\([0-9a-f-]*\).*/\1/p')
            echo "{\"type\":\"session.start\",\"data\":{\"sessionId\":\"$sid\"}}"
            printf '{"type":"assistant.message_delta","data":{"deltaContent":"Copilot got: %s"}}\n' "$msg"
            echo "{\"type\":\"result\",\"sessionId\":\"$sid\",\"exitCode\":0}"
            """);
        var http = _app.CreateClient();

        var first = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "Hello", agent = "copilot" }));
        Assert.Equal("Copilot got: Hello", (string?)first[0]["value"]);
        var session = (string?)first[^1]["sessionId"];

        var second = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "Again", sessionId = session, agent = "copilot" }));
        Assert.Equal("Copilot got: Again", (string?)second[0]["value"]);
        Assert.Equal(session, (string?)second[^1]["sessionId"]);
    }

    [Fact]
    public async Task A_program_that_stops_without_answering_is_reported()
    {
        if (OperatingSystem.IsWindows()) return;
        _app.ClaudePath = Fake("fake-claude", "cat >/dev/null\necho 'Not logged in · Please run /login' >&2\nexit 1\n");
        var events = await Events(await _app.CreateClient().PostAsJsonAsync("/api/chat", new { message = "hi", agent = "claude" }));
        Assert.Equal("not-signed-in", (string?)Assert.Single(events)["code"]);
    }
}
