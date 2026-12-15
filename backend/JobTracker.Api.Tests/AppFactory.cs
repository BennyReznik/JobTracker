using JobTracker.Api.Search;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Api.Tests;


/// <summary>Starts the real app with an empty data folder of its own.</summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    public TempDir Data { get; } = new();

    /// <summary>The programs the chat runs. Never the real AI tools in tests: missing files unless a test sets a stand-in.</summary>
    public string ClaudePath { get; set; }
    public string CopilotPath { get; set; }

    /// <summary>
    /// The job boards the app reads, and what it finds behind a pasted link. Never the real ones in tests: set before
    /// the first request; unset, they answer that nothing can be read.
    /// </summary>
    public IJobBoardReader Boards { get; set; } = new NoBoards();
    public IBoardDetector Detector { get; set; } = new NoBoards();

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
        // No job-board checks on a timer: the tests check when they ask, with stand-in boards.
        builder.UseSetting("JobSearch:Enabled", "false");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(_ => Boards);
            services.AddSingleton(_ => Detector);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Data.Dispose();
    }

    private sealed class NoBoards : IJobBoardReader, IBoardDetector
    {
        public Task<BoardRead> ReadAsync(Models.JobBoardKind board, string slug, CancellationToken ct) =>
            throw new BoardException("No job boards in the tests.");

        public Task<BoardRef> DetectAsync(string input, CancellationToken ct) =>
            throw new BoardException("No job boards in the tests.");
    }
}
