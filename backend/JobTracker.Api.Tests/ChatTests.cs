using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobTracker.Api.Ai;

namespace JobTracker.Api.Tests;

public class ChatStreamReaderTests
{
    private static string Line(object value) => JsonSerializer.Serialize(value);

    [Fact]
    public void Turns_Claude_Code_output_into_chat_events()
    {
        var reader = new ChatStreamReader();
        var session = "6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11";
        var lines = new[]
        {
            Line(new { type = "system", subtype = "init", session_id = session, mcp_servers = new[] { new { name = "job-tracker", status = "connected" } } }),
            Line(new { type = "stream_event", @event = new { type = "content_block_delta", delta = new { type = "text_delta", text = "Looks " } } }),
            Line(new { type = "stream_event", @event = new { type = "content_block_start", content_block = new { type = "tool_use", name = "mcp__job-tracker__add_job" } } }),
            Line(new { type = "assistant", message = new { content = new[] { new { type = "text", text = "Looks " } } } }),  // repeats the deltas: ignored
            "not json at all",
            Line(new { type = "stream_event", @event = new { type = "content_block_delta", delta = new { type = "text_delta", text = "good." } } }),
            Line(new { type = "result", subtype = "success", is_error = false, result = "Looks good.", session_id = session }),
        };

        var events = lines.SelectMany(reader.Read).ToList();

        Assert.Equal<ChatEvent>(
        [
            new ChatEvent.Text("Looks "),
            new ChatEvent.Tool("add_job", "Adding the job to your tracker", true),
            new ChatEvent.Text("good."),
            new ChatEvent.Done(session),
        ], events);
        Assert.True(reader.Finished);
    }

    [Fact]
    public void Says_how_to_sign_in_when_Claude_Code_is_not_signed_in()
    {
        var events = new ChatStreamReader().Read(Line(new { type = "result", subtype = "success", is_error = false, result = "Not logged in · Please run /login" })).ToList();
        Assert.Equal("not-signed-in", Assert.IsType<ChatEvent.Error>(Assert.Single(events)).Code);
    }

    [Fact]
    public void Reports_errors_and_an_unreachable_connector()
    {
        var reader = new ChatStreamReader();
        var failed = reader.Read(Line(new { type = "system", subtype = "init", mcp_servers = new[] { new { name = "job-tracker", status = "failed" } } })).Single();
        Assert.Contains("connector", Assert.IsType<ChatEvent.Error>(failed).Message);

        var error = reader.Read(Line(new { type = "result", subtype = "error_during_execution", is_error = true, result = "Overloaded" })).Single();
        Assert.Equal("Overloaded", Assert.IsType<ChatEvent.Error>(error).Message);
    }

    [Theory]
    [InlineData("mcp__job-tracker__update_job", "update_job", true)]
    [InlineData("mcp__job-tracker__list_jobs", "list_jobs", false)]
    [InlineData("WebFetch", "WebFetch", false)]
    [InlineData("something_new", "something_new", false)]
    public void Labels_tools_and_marks_the_ones_that_change_jobs(string tool, string name, bool changes)
    {
        var e = ChatStreamReader.Describe(tool);
        Assert.Equal(name, e.Name);
        Assert.Equal(changes, e.Changes);
        Assert.False(string.IsNullOrEmpty(e.Label));
    }

    [Fact]
    public void Claude_Code_gets_only_the_tracker_and_web_tools()
    {
        var args = ClaudeCodeChat.Arguments("/data/chat/mcp.json", "/data/chat/page-prompt.md", sessionId: null);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Equal("WebFetch,WebSearch", args[args.IndexOf("--tools") + 1]);
        Assert.Contains("mcp__job-tracker", args);
        Assert.DoesNotContain("--resume", args);
        Assert.DoesNotContain(args, a => a.Contains("dangerously", StringComparison.OrdinalIgnoreCase));

        var resumed = ClaudeCodeChat.Arguments("m.json", "p.md", "6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11");
        Assert.Equal("6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11", resumed[resumed.IndexOf("--resume") + 1]);
    }
}

public class ChatApiTests : IAsyncDisposable
{
    private readonly AppFactory _app = new();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>A stand-in for Claude Code: a shell script that prints what `claude -p` would.</summary>
    private void FakeClaude(string script)
    {
        var path = _app.Data.File("fake-claude");
        File.WriteAllText(path, "#!/bin/sh\n" + script.Replace("\r\n", "\n"));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _app.ClaudePath = path;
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
    public async Task Without_Claude_Code_the_chat_says_how_to_set_it_up()
    {
        var http = _app.CreateClient();
        Assert.False((bool)(await http.GetFromJsonAsync<JsonObject>("/api/chat/status"))!["available"]!);

        var events = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "hi" }));
        Assert.Equal("not-installed", (string?)Assert.Single(events)["code"]);
    }

    [Fact]
    public async Task An_empty_message_is_refused()
    {
        var http = _app.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat", new { message = "  " })).StatusCode);
    }

    [Fact]
    public async Task Streams_the_reply_and_passes_the_message_on_stdin()
    {
        if (OperatingSystem.IsWindows()) return;   // the stand-in is a shell script; runs in Docker and on GitHub
        // Echo the message (read from stdin) back as the reply, and show which arguments it got.
        FakeClaude("""
            msg=$(cat)
            case "$*" in *--resume\ 6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11*) resumed=yes ;; *) resumed=no ;; esac
            echo '{"type":"system","subtype":"init","session_id":"6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11","mcp_servers":[{"name":"job-tracker","status":"connected"}]}'
            printf '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"You said: %s (resumed: %s)"}}}\n' "$msg" "$resumed"
            echo '{"type":"stream_event","event":{"type":"content_block_start","content_block":{"type":"tool_use","name":"mcp__job-tracker__add_job"}}}'
            echo '{"type":"result","subtype":"success","is_error":false,"result":"ok","session_id":"6f1c2c43-9f43-4b8e-a0a8-1b2f7d1c0e11"}'
            """);
        var http = _app.CreateClient();
        Assert.True((bool)(await http.GetFromJsonAsync<JsonObject>("/api/chat/status"))!["available"]!);

        var first = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "Add the Contoso job" }));
        Assert.Equal(["text", "tool", "done"], first.Select(e => (string?)e["type"]));
        Assert.Equal("You said: Add the Contoso job (resumed: no)", (string?)first[0]["value"]);
        Assert.True((bool)first[1]["changes"]!);
        var session = (string?)first[2]["sessionId"];

        var second = await Events(await http.PostAsJsonAsync("/api/chat", new { message = "Thanks", sessionId = session }));
        Assert.Equal("You said: Thanks (resumed: yes)", (string?)second[0]["value"]);

        // The AI gets the connector's address and an empty folder of its own.
        var mcp = JsonNode.Parse(await File.ReadAllTextAsync(_app.Data.File("chat", "mcp.json")))!;
        Assert.EndsWith("/mcp", (string?)mcp["mcpServers"]!["job-tracker"]!["url"]);
    }

    [Fact]
    public async Task A_program_that_stops_without_answering_is_reported()
    {
        if (OperatingSystem.IsWindows()) return;
        FakeClaude("cat >/dev/null\necho 'Not logged in · Please run /login' >&2\nexit 1\n");
        var events = await Events(await _app.CreateClient().PostAsJsonAsync("/api/chat", new { message = "hi" }));
        Assert.Equal("not-signed-in", (string?)Assert.Single(events)["code"]);
    }
}
