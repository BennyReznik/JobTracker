using System.Text.Json.Nodes;
using JobTracker.Api.Connector;

namespace JobTracker.Api.Tests;

/// <summary>"Set it up for me": adding job-tracker to an AI app's JSON settings without breaking them.</summary>
public class AiToolSetupTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static JsonObject Entry(string url = "http://localhost:5100/mcp") => new() { ["url"] = url };

    private JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    private string[] Backups(string path) =>
        Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".backup-*");

    [Fact]
    public void Creates_the_file_and_its_folder()
    {
        var path = _dir.File(".cursor", "mcp.json");

        var result = AiToolSetup.MergeJson(path, "mcpServers", Entry());

        Assert.True(result.Ok);
        Assert.Equal("http://localhost:5100/mcp", (string?)Read(path)["mcpServers"]!["job-tracker"]!["url"]);
        Assert.Empty(Backups(path));
    }

    [Fact]
    public void Keeps_everything_else_and_backs_up_the_old_file()
    {
        var path = _dir.File("mcp.json");
        File.WriteAllText(path, """
            {
              // a comment, which some apps allow
              "theme": "dark",
              "mcpServers": { "other": { "command": "other.exe" } },
            }
            """);

        var result = AiToolSetup.MergeJson(path, "mcpServers", Entry());

        Assert.True(result.Ok);
        var root = Read(path);
        Assert.Equal("dark", (string?)root["theme"]);
        Assert.Equal("other.exe", (string?)root["mcpServers"]!["other"]!["command"]);
        Assert.NotNull(root["mcpServers"]!["job-tracker"]);
        Assert.Single(Backups(path));
        Assert.Contains("backup", result.Message);
    }

    [Fact]
    public void Running_it_twice_changes_nothing_the_second_time()
    {
        var path = _dir.File("mcp.json");
        AiToolSetup.MergeJson(path, "mcpServers", Entry());

        var again = AiToolSetup.MergeJson(path, "mcpServers", Entry());

        Assert.True(again.Ok);
        Assert.Contains("already set up", again.Message);
        Assert.Empty(Backups(path));
    }

    [Fact]
    public void A_new_address_replaces_the_old_entry()
    {
        var path = _dir.File("mcp.json");
        AiToolSetup.MergeJson(path, "mcpServers", Entry("http://localhost:5100/mcp"));

        var result = AiToolSetup.MergeJson(path, "mcpServers", Entry("http://localhost:5200/mcp"));

        Assert.True(result.Ok);
        Assert.StartsWith("Updated", result.Message);
        Assert.Equal("http://localhost:5200/mcp", (string?)Read(path)["mcpServers"]!["job-tracker"]!["url"]);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    public void Invalid_settings_are_left_alone(string content)
    {
        var path = _dir.File("mcp.json");
        File.WriteAllText(path, content);

        var result = AiToolSetup.MergeJson(path, "mcpServers", Entry());

        Assert.False(result.Ok);
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void An_unexpected_section_is_left_alone()
    {
        var path = _dir.File("mcp.json");
        File.WriteAllText(path, """{ "mcpServers": "not an object" }""");

        var result = AiToolSetup.MergeJson(path, "mcpServers", Entry());

        Assert.False(result.Ok);
        Assert.Contains("mcpServers", result.Message);
    }

    [Fact]
    public void Apps_start_the_program_with_mcp()
    {
        var exe = Path.Combine("C:", "Apps", "JobTracker.exe");
        var (command, args) = AiToolSetup.StdioCommand(exe);
        Assert.Equal(exe, command);
        Assert.Equal(["mcp"], args);
    }

    [Fact]
    public void Under_dotnet_the_app_dll_is_passed_first()
    {
        var (command, args) = AiToolSetup.StdioCommand("/usr/share/dotnet/dotnet");
        Assert.Equal("/usr/share/dotnet/dotnet", command);
        Assert.Equal(2, args.Length);
        Assert.EndsWith(".dll", args[0]);
        Assert.Equal("mcp", args[1]);
    }

    [Fact]
    public void An_unknown_app_is_refused()
    {
        var result = AiToolSetup.Run("notepad", "http://localhost:5100/mcp", "JobTracker");
        Assert.False(result.Ok);
        Assert.Contains("claude-desktop", result.Message);
    }

    [Theory]
    [InlineData(@"C:\Users\Dana\JobTracker\JobTracker.exe", @"'C:\Users\Dana\JobTracker\JobTracker.exe'")]
    [InlineData("mcp", "'mcp'")]
    // An apostrophe would end a TOML literal string, so it becomes a basic string with escaped backslashes.
    [InlineData(@"C:\Users\O'Brien\JobTracker.exe", @"""C:\\Users\\O'Brien\\JobTracker.exe""")]
    [InlineData("/home/o'brien/say \"hi\"", @"""/home/o'brien/say \""hi\""""")]
    public void Codex_paths_are_valid_TOML_strings(string value, string expected) =>
        Assert.Equal(expected, AiToolSetup.TomlString(value));
}
