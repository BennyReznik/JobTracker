using System.Net;
using JobTracker.Api.Models;
using JobTracker.Api.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobTracker.Api.Tests.Search;

/// <summary>Reading the posting behind a tracked job's link.</summary>
public class PostingReaderTests
{
    private const string Role = "Senior Backend Engineer (Payments)";
    private static readonly string Long = string.Concat(Enumerable.Repeat("You know C# and Docker and like working with people. ", 20));

    [Theory]
    [InlineData("https://job-boards.greenhouse.io/acme/jobs/1234567", JobBoardKind.Greenhouse, "acme", "1234567")]
    [InlineData("https://job-boards.greenhouse.io/embed/job_app?for=acme&token=1234567", JobBoardKind.Greenhouse, "acme", "1234567")]
    [InlineData("https://jobs.lever.co/acme/aaaa-bbbb/apply", JobBoardKind.Lever, "acme", "aaaa-bbbb")]
    [InlineData("https://jobs.ashbyhq.com/acme/aaaa-bbbb", JobBoardKind.Ashby, "acme", "aaaa-bbbb")]
    [InlineData("https://jobs.smartrecruiters.com/Acme/123456789-backend-engineer", JobBoardKind.SmartRecruiters, "Acme", "123456789")]
    [InlineData("https://jobs.nvidia.com/careers/job/123456789?hl=en", JobBoardKind.Eightfold, "jobs.nvidia.com/nvidia.com/", "123456789")]
    public void Finds_the_job_in_a_board_link(string url, JobBoardKind board, string slug, string id) =>
        Assert.Equal((new BoardRef(board, slug), id), PostingReader.JobOnBoard(new Uri(url)));

    [Theory]
    [InlineData("https://jobs.lever.co/acme")]
    [InlineData("https://acme.example/careers/12")]
    public void Other_links_are_not_a_job_on_a_board(string url) => Assert.Null(PostingReader.JobOnBoard(new Uri(url)));

    [Fact]
    public void Reads_the_data_for_search_engines()
    {
        var html = $$"""<html><script type="application/ld+json">{"@graph":[{"@type":"Organization"},{"@type":"JobPosting","description":"<p>Requirements: {{Long}}</p><ul><li>Kafka</li></ul>"}]}</script><body>Menu</body></html>""";
        var text = PostingReader.FromPage(html, Role);
        Assert.StartsWith("Requirements: You know C#", text);
        Assert.EndsWith("Kafka", text);
    }

    [Fact]
    public void Reads_the_data_Comeet_puts_in_the_page()
    {
        var html = """<script>var COMPANY_POSITION_DATA = {"custom_fields": null}; POSITION_DATA = {"name": "x", "custom_fields": {"details": [{"name": "Description", "value": "\u003Cp\u003EWe build things.\u003C/p\u003E"}, {"name": "Requirements", "value": "\u003Cli\u003EC# }; and Redis\u003C/li\u003E"}]}}; other = 1;</script>""";
        Assert.Equal("Description\nWe build things.\n\nRequirements\nC# }; and Redis", PostingReader.FromPage(html, Role));
    }

    private static string Page(string title, string text) =>
        $"<html><head><title>x</title><style>.java{{}}</style></head><body><nav>Java Python</nav><h1>{title}</h1><p>{text}</p><script>var python = 1;</script><footer>Ruby</footer></body></html>";

    [Fact]
    public void Reads_the_text_of_a_plain_page_without_its_menus_and_scripts()
    {
        var text = PostingReader.FromPage(Page("Senior Backend Engineer, Payments", "Requirements: " + Long), Role);
        Assert.Contains("C# and Docker", text);
        Assert.DoesNotContain("Python", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ruby", text);
    }

    [Fact]
    public void The_start_of_a_posting_is_not_enough_when_the_page_has_it_all()
    {
        var html = Page("Senior Backend Engineer, Payments", "Requirements: Kafka. " + Long)
            + $$"""<script type="application/ld+json">{"@type":"JobPosting","description":"About us. {{Long}}"}</script>""";
        Assert.Contains("Kafka", PostingReader.FromPage(html, Role));
    }

    [Fact]
    public void The_title_can_be_in_the_header()
    {
        var html = $"<header><h1 class='a'>Senior <b>Backend</b> Engineer - Payments</h1></header><p>Requirements: {Long}</p>";
        Assert.NotNull(PostingReader.FromPage(html, Role));
        Assert.Null(PostingReader.FromPage(html, "Data Scientist"));
    }

    [Fact]
    public void Reads_a_job_on_BambooHR()
    {
        Assert.Equal("https://acme.bamboohr.com/careers/12/detail", PostingReader.BambooHrData(new Uri("https://acme.bamboohr.com/careers/12?source=x"))?.ToString());
        Assert.Null(PostingReader.BambooHrData(new Uri("https://acme.bamboohr.com/careers")));
        Assert.Null(PostingReader.BambooHrData(new Uri("https://acme.example/careers/12")));
        Assert.Equal("You know C#.", PostingReader.FromBambooHr("""{"result":{"jobOpening":{"description":"<p>You know C#.</p>"}}}"""));
        Assert.Null(PostingReader.FromBambooHr("""{"result":{"jobOpening":null}}"""));
    }

    [Fact]
    public void A_page_that_is_not_that_job_gives_nothing()
    {
        // The list of jobs a closed job's link leads to, a page without requirements, and a "job closed" message.
        Assert.Null(PostingReader.FromPage(Page("Open positions", "Requirements: " + Long), Role));
        Assert.Null(PostingReader.FromPage(Page("Senior Backend Engineer, Payments", Long), Role));
        Assert.Null(PostingReader.FromPage(Page("Senior Backend Engineer, Payments", "Requirements. This job is closed."), Role));
    }

    private static PostingReader Reader(IJobBoardReader boards, HttpStatusCode status, string html) =>
        new(new HttpClient(new Site(status, html)), boards, NullLogger<PostingReader>.Instance);

    [Fact]
    public async Task A_board_link_is_read_from_the_board_and_the_page_is_the_fallback()
    {
        var page = Page("Senior Backend Engineer, Payments", "Requirements: " + Long);
        var url = "https://jobs.lever.co/acme/a1";
        Assert.Equal("From the board", await Reader(new Board("From the board"), HttpStatusCode.OK, page).ReadAsync(url, Role, default));
        Assert.Contains("C# and Docker", await Reader(new Board(null), HttpStatusCode.OK, page).ReadAsync(url, Role, default));
        Assert.Null(await Reader(new Board(null), HttpStatusCode.NotFound, page).ReadAsync(url, Role, default));
        Assert.Null(await Reader(new Board(null), HttpStatusCode.OK, page).ReadAsync("file:///c:/secret.txt", Role, default));
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:4700::1111", true)]
    public void Only_public_addresses_are_opened(string address, bool open) => Assert.Equal(open, PostingReader.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task A_link_to_this_computer_is_refused()
    {
        using var http = PostingReader.PublicOnlyClient();
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://localhost:1/"));
        Assert.Contains("isn't a public address", e.ToString());
    }

    private sealed class Site(HttpStatusCode status, string html) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(html) });
    }

    private sealed class Board(string? text) : IJobBoardReader
    {
        public Task<BoardRead> ReadAsync(JobBoardKind board, string slug, CancellationToken ct) => throw new BoardException("Not asked for.");
        public Task<string?> DescribeAsync(JobBoardKind board, string slug, string externalId, CancellationToken ct) =>
            text is null ? throw new BoardException("Closed.") : Task.FromResult<string?>(text);
    }
}
