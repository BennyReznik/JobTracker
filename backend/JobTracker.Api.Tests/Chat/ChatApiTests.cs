using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobTracker.Api.Tests;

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
