using JobTracker.Api.Connector;

namespace JobTracker.Api.Tests;

public class AiConnectionTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Remembers_the_first_use_only()
    {
        var connection = new AiConnection(_dir.Path);
        Assert.Null(connection.FirstUsedUtc);

        connection.MarkUsed();
        var first = connection.FirstUsedUtc;
        Assert.NotNull(first);

        // Another process (the "mcp" command) sees it too, and marking again keeps the first time.
        var other = new AiConnection(_dir.Path);
        other.MarkUsed();
        Assert.Equal(first, other.FirstUsedUtc);
    }
}
