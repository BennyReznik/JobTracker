using System.Text.Json;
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
