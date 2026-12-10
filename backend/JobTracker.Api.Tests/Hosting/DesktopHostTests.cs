using JobTracker.Api.Hosting;

namespace JobTracker.Api.Tests;

public class DesktopHostTests
{
    // These options keep it running with no page to close, so the Windows program keeps a window to stop it with.
    [Theory]
    [InlineData(new[] { "--StopWhenClosed=false" }, true)]
    [InlineData(new[] { "--OpenBrowser=false" }, true)]
    [InlineData(new[] { "--stopwhenclosed", "false" }, true)]
    [InlineData(new[] { "--urls", "http://localhost:5200", "--OpenBrowser=false" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--urls", "http://localhost:5200" }, false)]
    [InlineData(new[] { "--StopWhenClosed=true" }, false)]
    public void Options_that_keep_it_running_without_a_page(string[] args, bool keeps) =>
        Assert.Equal(keeps, DesktopHost.KeepsRunningWithoutPage(args));
}
