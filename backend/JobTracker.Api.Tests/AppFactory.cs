using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace JobTracker.Api.Tests;


/// <summary>Starts the real app with an empty data folder of its own.</summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    public TempDir Data { get; } = new();

    /// <summary>The programs the chat runs. Never the real AI tools in tests: missing files unless a test sets a stand-in.</summary>
    public string ClaudePath { get; set; }
    public string CopilotPath { get; set; }

    public AppFactory()
    {
        ClaudePath = Data.File("no-claude-here");
        CopilotPath = Data.File("no-copilot-here");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("DataDirectory", Data.Path);
        builder.UseSetting("OpenBrowser", "false");
        builder.UseSetting("Chat:ClaudePath", ClaudePath);
        builder.UseSetting("Chat:CopilotPath", CopilotPath);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Data.Dispose();
    }
}
