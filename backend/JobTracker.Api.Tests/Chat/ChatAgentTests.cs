using JobTracker.Api.Chat;

namespace JobTracker.Api.Tests;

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
