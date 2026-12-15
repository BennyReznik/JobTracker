using JobTracker.Api.Models;
using JobTracker.Api.Search;

namespace JobTracker.Api.Tests.Search;

/// <summary>Reading the boards' answers (shaped like their real public job lists), and finding a company's board.</summary>
public class JobBoardsTests
{
    [Fact]
    public void Reads_a_Greenhouse_board_with_its_HTML_description_as_text()
    {
        var read = JobBoardReader.ParseGreenhouse("""
            {"jobs":[{
              "absolute_url":"https://acme.example/jobs?gh_jid=101","id":101,"title":"Backend Engineer",
              "company_name":"Acme","location":{"name":"Springfield, Israel"},
              "first_published":"2026-12-01T10:00:00+02:00","updated_at":"2026-12-05T10:00:00+02:00",
              "content":"&lt;h2&gt;About us&lt;/h2&gt;&lt;p&gt;We build &amp;amp; ship.&lt;/p&gt;&lt;ul&gt;&lt;li&gt;C#&lt;/li&gt;&lt;li&gt;SQL&lt;/li&gt;&lt;/ul&gt;"
            },{"id":102,"title":"No link"}],"meta":{"total":2}}
            """);

        Assert.Equal("Acme", read.CompanyName);
        var job = Assert.Single(read.Jobs);
        Assert.Equal(("101", "Backend Engineer", "Springfield, Israel"), (job.ExternalId, job.Role, job.Location));
        Assert.Equal("https://acme.example/jobs?gh_jid=101", job.Url);
        Assert.Equal(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), job.PostedUtc);
        Assert.Equal("About us\nWe build & ship.\nC#\nSQL", job.Description);
        Assert.Null(job.Remote);
    }

    [Fact]
    public void Reads_a_Lever_board_with_its_workplace_type()
    {
        var read = JobBoardReader.ParseLever("""
            [{"id":"a1","text":"Platform Engineer","hostedUrl":"https://jobs.lever.co/acme/a1","createdAt":1764583200000,
              "workplaceType":"remote","categories":{"location":"Israel"},"descriptionPlain":"  Build   things. \n\n\n\nWell. "},
             {"id":"a2","text":"Office Manager","hostedUrl":"https://jobs.lever.co/acme/a2","workplaceType":"onsite",
              "categories":{"location":"Remote - EMEA"}}]
            """);

        Assert.Collection(read.Jobs,
            j =>
            {
                Assert.Equal(("a1", "Platform Engineer", true), (j.ExternalId, j.Role, j.Remote));
                Assert.Equal("Build things.\n\nWell.", j.Description);
                Assert.Equal(new DateTime(2025, 12, 1, 10, 0, 0, DateTimeKind.Utc), j.PostedUtc);
            },
            j => Assert.Equal(false, j.Remote));
    }

    [Fact]
    public void Reads_an_Ashby_board_without_unlisted_jobs()
    {
        var read = JobBoardReader.ParseAshby("""
            {"jobs":[
              {"id":"x1","title":" Data Engineer ","location":"Tel Aviv","isRemote":false,"isListed":true,
               "jobUrl":"https://jobs.ashbyhq.com/acme/x1","publishedAt":"2026-11-30T09:00:00.000+00:00","descriptionPlain":"Data."},
              {"id":"x2","title":"Hidden","isListed":false,"jobUrl":"https://jobs.ashbyhq.com/acme/x2"}]}
            """);

        var job = Assert.Single(read.Jobs);
        Assert.Equal(("x1", "Data Engineer", "Tel Aviv", false), (job.ExternalId, job.Role, job.Location, job.Remote));
        Assert.Equal("https://jobs.ashbyhq.com/acme/x1", job.Url);
    }

    [Fact]
    public void Reads_a_SmartRecruiters_page_and_builds_the_job_links()
    {
        var read = JobBoardReader.ParseSmartRecruiters("""
            {"offset":0,"limit":100,"totalFound":250,"content":[{"id":"744000","name":"QA Engineer",
              "company":{"identifier":"Acme","name":"Acme Ltd"},"releasedDate":"2026-12-14T19:29:20.088Z",
              "location":{"city":"Springfield","country":"il","remote":true,"fullLocation":"Springfield, Israel"}}]}
            """, "Acme", out var total);

        Assert.Equal(250, total);
        Assert.Equal("Acme Ltd", read.CompanyName);
        var job = Assert.Single(read.Jobs);
        Assert.Equal(("744000", "QA Engineer", "Springfield, Israel", true), (job.ExternalId, job.Role, job.Location, job.Remote));
        Assert.Equal("https://jobs.smartrecruiters.com/Acme/744000", job.Url);
    }

    [Fact]
    public void An_unexpected_answer_reads_as_no_jobs()
    {
        Assert.Empty(JobBoardReader.ParseGreenhouse("""{"error":"nope"}""").Jobs);
        Assert.Empty(JobBoardReader.ParseLever("""{"ok":false}""").Jobs);
        Assert.Empty(JobBoardReader.ParseAshby("[]").Jobs);
    }

    [Theory]
    [InlineData("https://boards.greenhouse.io/acme", JobBoardKind.Greenhouse, "acme")]
    [InlineData("https://job-boards.greenhouse.io/acme/jobs/4567", JobBoardKind.Greenhouse, "acme")]
    [InlineData("https://boards.greenhouse.io/embed/job_board?for=acme&b=x", JobBoardKind.Greenhouse, "acme")]
    [InlineData("https://boards-api.greenhouse.io/v1/boards/acme/jobs", JobBoardKind.Greenhouse, "acme")]
    [InlineData("https://jobs.lever.co/acme-labs/6ed76ce8-4156", JobBoardKind.Lever, "acme-labs")]
    [InlineData("https://jobs.ashbyhq.com/acme/34413f8d/application", JobBoardKind.Ashby, "acme")]
    [InlineData("https://jobs.smartrecruiters.com/AcmeGroup/744000167024609-qa", JobBoardKind.SmartRecruiters, "AcmeGroup")]
    [InlineData("https://careers.smartrecruiters.com/AcmeGroup", JobBoardKind.SmartRecruiters, "AcmeGroup")]
    public void Knows_a_job_board_link(string link, JobBoardKind board, string slug) =>
        Assert.Equal(new BoardRef(board, slug), BoardDetector.FromLink(new Uri(link)));

    [Theory]
    [InlineData("https://acme.example/careers")]
    [InlineData("https://boards.greenhouse.io/")]
    [InlineData("https://www.linkedin.com/jobs/view/123")]
    public void Other_links_are_not_a_board(string link) =>
        Assert.Null(BoardDetector.FromLink(new Uri(link)));

    [Fact]
    public void Finds_the_board_in_a_careers_page()
    {
        var html = """
            <html><head><title>Careers</title></head><body>
              <a href="https://twitter.com/acme">Follow us</a>
              <div id="grnhse_app"></div>
              <script src="https://boards.greenhouse.io/embed/job_board/js?for=acme"></script>
            </body></html>
            """;
        Assert.Equal(new BoardRef(JobBoardKind.Greenhouse, "acme"), BoardDetector.FromPage(html));
    }

    [Fact]
    public void Finds_a_board_link_written_in_a_script()
    {
        var html = """<script>window.jobs = {"url":"https:\/\/jobs.lever.co\/acme\/a1"};</script>""";
        Assert.Equal(new BoardRef(JobBoardKind.Lever, "acme"), BoardDetector.FromPage(html));
    }

    [Fact]
    public void A_careers_page_without_a_board_has_none() =>
        Assert.Null(BoardDetector.FromPage("<html><body><a href='/jobs/1'>Engineer</a></body></html>"));

    [Fact]
    public async Task Says_what_to_paste_when_the_input_is_not_a_link()
    {
        var detector = new BoardDetector(new HttpClient());
        var e = await Assert.ThrowsAsync<BoardException>(() => detector.DetectAsync("acme", CancellationToken.None));
        Assert.Contains("Paste the link", e.Message);
    }

    [Fact]
    public void Names_a_company_from_its_board_id() =>
        Assert.Equal("Acme Labs", JobWatcher.NameFromSlug("acme-labs"));

    [Fact]
    public void Cuts_a_long_description_at_a_word()
    {
        var text = string.Join(' ', Enumerable.Repeat("word", 200));
        var snippet = Text.Snippet(text, 50)!;
        Assert.True(snippet.Length <= 51);
        Assert.EndsWith("word…", snippet);
        Assert.Equal("short", Text.Snippet("short"));
    }
}

public class SearchFilterTests
{
    private static BoardJob Job(string role, string? location = null, bool? remote = null, string? description = null) =>
        new("1", role, location, remote, "https://jobs.example/1", null, description);

    private static SearchFilter Filter(string keywords = "", string locations = "", string exclude = "") =>
        new(new SearchSettings { Keywords = keywords, Locations = locations, Exclude = exclude });

    [Fact]
    public void Empty_settings_let_every_job_through() =>
        Assert.True(Filter().Matches(Job("Anything")));

    [Fact]
    public void Keywords_match_whole_words_in_the_role_or_description()
    {
        var filter = Filter(keywords: "backend, .NET, C#");
        Assert.True(filter.Matches(Job("Senior Backend Engineer")));
        Assert.True(filter.Matches(Job("Software Engineer", description: "We use C# and SQL Server.")));
        Assert.True(filter.Matches(Job(".NET Developer")));
        Assert.False(filter.Matches(Job("Frontend Engineer", description: "React and TypeScript.")));
        Assert.False(Filter(keywords: "Java").Matches(Job("JavaScript Developer")));
    }

    [Fact]
    public void Locations_match_part_of_the_place_and_remote_matches_remote_jobs()
    {
        var filter = Filter(locations: "Springfield, remote");
        Assert.True(filter.Matches(Job("Dev", "Springfield, Israel")));
        Assert.True(filter.Matches(Job("Dev", "New York", remote: true)));
        Assert.True(filter.Matches(Job("Dev", "Remote - EMEA")));
        Assert.False(filter.Matches(Job("Dev", "Tel Aviv, Israel")));
        Assert.False(filter.Matches(Job("Dev")));
        Assert.False(Filter(locations: "Springfield").Matches(Job("Dev", "New York", remote: true)));
    }

    [Fact]
    public void Words_to_leave_out_drop_a_job_by_its_role()
    {
        var filter = Filter(keywords: "engineer", exclude: "intern, principal");
        Assert.False(filter.Matches(Job("Software Engineer Intern")));
        Assert.False(filter.Matches(Job("Principal Engineer")));
        Assert.True(filter.Matches(Job("Software Engineer", description: "Mentor our interns.")));
    }

    [Fact]
    public void Knows_a_tracked_job_by_its_link_or_its_company_and_role()
    {
        var skipped = new Job { Company = "Acme", Role = "Backend  Engineer", Status = JobStatus.Skipped };
        var applied = new Job { Company = "Other", Role = "Dev", Url = "https://jobs.lever.co/other/a1/" };
        var tracked = new TrackedJobs([skipped, applied]);

        Assert.Equal(new TrackedJob(skipped.Id, JobStatus.Skipped), tracked.Find(" acme ", "backend engineer", null));
        Assert.Equal(applied.Id, tracked.Find("Other Ltd", "Developer", "http://www.jobs.lever.co/other/a1")?.Id);
        Assert.Null(tracked.Find("Acme", "Frontend Engineer", "https://jobs.lever.co/acme/x"));
    }
}
