using System.Net;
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
        Assert.Null(job.Workplace);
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
                Assert.Equal(("a1", "Platform Engineer", Workplace.Remote), (j.ExternalId, j.Role, j.Workplace));
                Assert.Equal("Build things.\n\nWell.", j.Description);
                Assert.Equal(new DateTime(2025, 12, 1, 10, 0, 0, DateTimeKind.Utc), j.PostedUtc);
            },
            j => Assert.Equal(Workplace.OnSite, j.Workplace));
    }

    [Fact]
    public void A_Lever_description_has_its_requirement_lists()
    {
        var read = JobBoardReader.ParseLever("""
            [{"id":"a1","text":"Engineer","hostedUrl":"https://jobs.lever.co/acme/a1","descriptionPlain":"About us.",
              "lists":[{"text":"Requirements","content":"<li>C#</li><li>SQL</li>"}],"additionalPlain":"Apply now."}]
            """);
        Assert.Equal("About us.\n\nRequirements\nC#\nSQL\n\nApply now.", read.Jobs[0].Description);
    }

    [Fact]
    public void Reads_one_SmartRecruiters_job()
    {
        var text = JobBoardReader.ParseSmartRecruitersJob("""
            {"id":"1","jobAd":{"sections":{
              "companyDescription":{"title":"Company","text":"<p>We build.</p>"},
              "jobDescription":{"title":"Job","text":"<p>Write C#.</p>"},
              "qualifications":{"title":"Qualifications","text":"<ul><li>SQL</li></ul>"},
              "additionalInformation":{"title":"More"}}}}
            """);
        Assert.Equal("Job\nWrite C#.\n\nQualifications\nSQL\n\nCompany\nWe build.", text);
        Assert.Null(JobBoardReader.ParseSmartRecruitersJob("""{"id":"1"}"""));
    }

    [Fact]
    public void Reads_an_Ashby_board_without_unlisted_jobs()
    {
        var read = JobBoardReader.ParseAshby("""
            {"jobs":[
              {"id":"x1","title":" Data Engineer ","location":"Tel Aviv","isRemote":true,"workplaceType":"Hybrid","isListed":true,
               "jobUrl":"https://jobs.ashbyhq.com/acme/x1","publishedAt":"2026-11-30T09:00:00.000+00:00","descriptionPlain":"Data."},
              {"id":"x2","title":"Hidden","isListed":false,"jobUrl":"https://jobs.ashbyhq.com/acme/x2"}]}
            """);

        var job = Assert.Single(read.Jobs);
        Assert.Equal(("x1", "Data Engineer", "Tel Aviv", Workplace.Hybrid), (job.ExternalId, job.Role, job.Location, job.Workplace));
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
        Assert.Equal(("744000", "QA Engineer", "Springfield, Israel", Workplace.Remote), (job.ExternalId, job.Role, job.Location, job.Workplace));
        Assert.Equal("https://jobs.smartrecruiters.com/Acme/744000", job.Url);
    }

    private const string ComeetHtml = """
        <script>var COMPANY_DATA ;
          COMPANY_DATA = {"name": "Acme", "company_uid": "12.34A"};
          COMPANY_POSITIONS_DATA = [
            {"uid": "56.789", "name": "Backend Engineer ", "workplace_type": "Hybrid", "time_updated": "2026-12-28T20:20:23Z",
             "location": {"name": "Tel-Aviv, Israel", "country": "IL", "city": "Tel Aviv-Yafo", "is_remote": true},
             "url_comeet_hosted_page": "https://www.comeet.com/jobs/acme/12.34A/backend-engineer/56.789", "url_active_page": "https://acme.example/careers",
             "custom_fields": {"details": [{"name": "Description", "value": "\u003Cp\u003EWe build }; things.\u003C/p\u003E"},
               {"name": "Requirements", "value": "\u003Cul\u003E\u003Cli\u003EC#\u003C/li\u003E\u003C/ul\u003E"}, {"name": "Benefits", "value": null}]}},
            {"uid": "56.78A", "name": "Support Engineer", "workplace_type": null, "url_active_page": "https://acme.example/careers/2",
             "location": {"name": "Office", "country": "US", "city": "New York", "is_remote": true}, "custom_fields": null},
            {"uid": "56.78B", "name": "Inside only", "is_internal": true, "url_active_page": "https://acme.example/careers/3"}
          ];
          POSITION_DATA = null;</script>
        """;

    [Fact]
    public void Reads_the_jobs_in_a_Comeet_careers_page()
    {
        var read = ComeetPage.Parse(ComeetHtml);

        Assert.Equal("Acme", read.CompanyName);
        Assert.Collection(read.Jobs,
            j =>
            {
                Assert.Equal(("56.789", "Backend Engineer", Workplace.Hybrid), (j.ExternalId, j.Role, j.Workplace));
                Assert.Equal("Tel Aviv-Yafo, Israel", j.Location);
                Assert.Equal("https://www.comeet.com/jobs/acme/12.34A/backend-engineer/56.789", j.Url);
                Assert.Equal("Description\nWe build }; things.\n\nRequirements\nC#", j.Description);
                Assert.Null(j.PostedUtc);   // only the last change is known
            },
            j =>
            {
                Assert.Equal(("Office, New York, United States", Workplace.Remote), (j.Location, j.Workplace));
                Assert.Equal("https://acme.example/careers/2", j.Url);
                Assert.Null(j.Description);
            });
    }

    [Fact]
    public async Task Reads_a_Comeet_page_and_says_when_there_is_none()
    {
        var asked = new List<string>();
        var reader = new JobBoardReader(new HttpClient(new Answers(r =>
        {
            asked.Add(r.RequestUri!.AbsoluteUri);
            // An unknown company's link leads to Comeet's home page.
            return new(HttpStatusCode.OK) { Content = new StringContent(asked.Count == 1 ? ComeetHtml : "<html>Hire better</html>") };
        })));

        Assert.Equal(2, (await reader.ReadAsync(JobBoardKind.Comeet, "acme/12.34A", default)).Jobs.Count);
        Assert.Equal(["https://www.comeet.com/jobs/acme/12.34A"], asked);
        await Assert.ThrowsAsync<BoardException>(() => reader.ReadAsync(JobBoardKind.Comeet, "acme/12.34B", default));
        await Assert.ThrowsAsync<BoardException>(() => reader.ReadAsync(JobBoardKind.Comeet, "acme/../x", default));
        Assert.Equal(2, asked.Count);
        // A company without open jobs is still there.
        Assert.Empty(ComeetPage.Parse("<script>COMPANY_POSITIONS_DATA = [];</script>").Jobs);
    }

    [Fact]
    public void Finds_Comeet_in_a_careers_page() =>
        Assert.Equal(new BoardRef(JobBoardKind.Comeet, "acme/12.34A"),
            BoardDetector.FromPage("""<a href="https://www.comeet.com/">Comeet</a> <a href="https://www.comeet.com/jobs/acme/12.34A/Backend Engineer/56.789">Backend Engineer</a>"""));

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
    [InlineData("https://www.comeet.com/jobs/acme/12.34A", JobBoardKind.Comeet, "acme/12.34A")]
    [InlineData("https://www.comeet.co/jobs/Acme.com/12.34a/backend-engineer/56.789", JobBoardKind.Comeet, "acme.com/12.34A")]
    public void Knows_a_job_board_link(string link, JobBoardKind board, string slug) =>
        Assert.Equal(new BoardRef(board, slug), BoardDetector.FromLink(new Uri(link)));

    [Theory]
    [InlineData("https://acme.example/careers")]
    [InlineData("https://boards.greenhouse.io/")]
    [InlineData("https://www.linkedin.com/jobs/view/123")]
    [InlineData("https://www.comeet.com/")]
    [InlineData("https://www.comeet.com/jobs/acme")]
    [InlineData("https://www.comeet.com/resources/blog/hiring")]
    public void Other_links_are_not_a_board(string link) =>
        Assert.Null(BoardDetector.FromLink(new Uri(link)));

    [Theory]
    [InlineData("https://jobs.nvidia.com/careers?location=Israel", "jobs.nvidia.com/nvidia.com/Israel")]
    [InlineData("https://jobs.nvidia.com/careers/job/893398291951", "jobs.nvidia.com/nvidia.com/")]
    [InlineData("https://jobs.careers.microsoft.com/global/en/search?location=Tel%20Aviv", "apply.careers.microsoft.com/microsoft.com/Tel%20Aviv")]
    public void Recognises_an_Eightfold_site_and_its_location(string link, string slug)
    {
        Assert.Equal(new BoardRef(JobBoardKind.Eightfold, slug), BoardDetector.FromLink(new Uri(link)));
        Assert.Equal(slug, EightfoldSite.FromSlug(slug)!.Slug);
    }

    [Theory]
    [InlineData("localhost/acme.com/")]
    [InlineData("127.0.0.1/acme.com/")]
    [InlineData("jobs.acme.com/acme.com&x=1/")]
    [InlineData("acme")]
    public void Other_text_is_not_an_Eightfold_site(string slug) => Assert.Null(EightfoldSite.FromSlug(slug));

    [Fact]
    public void Recognises_any_Eightfold_careers_page()
    {
        const string html = "<script src=\"https://app.eightfold.ai/x.js\"></script><code>{&#34;domain&#34;: &#34;acme.com&#34;, &#34;configs&#34;: {}}</code>";
        Assert.Equal("careers.acme.com/acme.com/Springfield", EightfoldSite.FromPage(new Uri("https://careers.acme.com/careers?location=Springfield"), html)!.Slug);
        Assert.Null(EightfoldSite.FromPage(new Uri("https://careers.acme.com/"), "<p>Jobs</p>"));
    }

    [Fact]
    public async Task Reads_every_page_of_an_Eightfold_site_and_waits_when_asked_to()
    {
        static string Page(int start, int count) => "{\"data\":{\"count\":12,\"positions\":[" + string.Join(",", Enumerable.Range(start, count).Select(i =>
            $$"""{"id":{{1000000 + i}},"name":"Engineer {{i}}","locations":["Israel, Tel Aviv","Israel, Springfield"],"postedTs":1797292800,"workLocationOption":"hybrid"}""")) + "]}}";
        var asked = new List<string>();
        var waits = new List<double>();
        var answers = new Queue<(HttpStatusCode, string)>(
            [(HttpStatusCode.OK, Page(0, 10)), (HttpStatusCode.TooManyRequests, ""), (HttpStatusCode.TooManyRequests, ""), (HttpStatusCode.OK, Page(10, 2))]);
        var reader = new JobBoardReader(new HttpClient(new Answers(r =>
        {
            asked.Add(r.RequestUri!.AbsoluteUri);
            var (code, body) = answers.Dequeue();
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }))) { Wait = (t, _) => { waits.Add(t.TotalSeconds); return Task.CompletedTask; } };

        var read = await reader.ReadAsync(JobBoardKind.Eightfold, "jobs.acme.com/acme.com/Israel", CancellationToken.None);

        Assert.Equal("Acme", read.CompanyName);
        Assert.Equal(12, read.Jobs.Count);
        Assert.Equal(("1000000", "Engineer 0", "Israel, Tel Aviv; Israel, Springfield", Workplace.Hybrid, "https://jobs.acme.com/careers/job/1000000"),
            (read.Jobs[0].ExternalId, read.Jobs[0].Role, read.Jobs[0].Location, read.Jobs[0].Workplace, read.Jobs[0].Url));
        Assert.Equal("https://jobs.acme.com/api/pcsx/search?domain=acme.com&query=&location=Israel&sort_by=timestamp&start=0", asked[0]);
        Assert.EndsWith("start=10", asked[^1]);
        Assert.Equal([1, 5, 10], waits);
    }

    [Fact]
    public async Task Reads_an_Eightfold_description_and_gives_up_politely()
    {
        var reader = new JobBoardReader(new HttpClient(new Answers(r => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("""{"data":{"id":1,"jobDescription":"<p>Write C#.</p><ul><li>SQL</li></ul>"}}""") })));
        Assert.Equal("Write C#.\nSQL", await reader.DescribeAsync(JobBoardKind.Eightfold, "jobs.acme.com/acme.com/", "1", CancellationToken.None));

        var calls = 0;
        var busy = new JobBoardReader(new HttpClient(new Answers(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.TooManyRequests); })))
            { Wait = (_, _) => Task.CompletedTask };
        var e = await Assert.ThrowsAsync<BoardException>(() => busy.ReadAsync(JobBoardKind.Eightfold, "jobs.acme.com/acme.com/", CancellationToken.None));
        Assert.Contains("429", e.Message);
        Assert.Equal(6, calls);
    }

    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }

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
    private static FoundJob Job(string role, string? location = null, bool remote = false, string? description = null) =>
        new() { Role = role, Location = location, Workplace = remote ? Workplace.Remote : null, Description = description };

    private static SearchFilter Filter(string keywords = "", string locations = "", string exclude = "") =>
        new(keywords, locations, exclude);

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

    [Theory]
    // Greenhouse: the company's own page, the application form, and a page with only the number.
    [InlineData("https://www.acme.example/job/4000000001/backend-engineer?gh_jid=4000000001", "4000000001")]
    [InlineData("https://job-boards.greenhouse.io/embed/job_app?for=acme&token=8000000003", "8000000003")]
    [InlineData("https://www.acme.example/careers-post/4000000002/", "4000000002")]
    // Comeet: the company's own page.
    [InlineData("https://www.acme.example/careers/position/?jobid=56.78A", "56.78A")]
    // Lever, Ashby and SmartRecruiters.
    [InlineData("https://jobs.lever.co/acme/8A6A1463-8425-4161-a504-9378cc83a903/apply", "8a6a1463-8425-4161-a504-9378cc83a903")]
    [InlineData("https://jobs.smartrecruiters.com/Acme/744000167024609-backend-engineer", "744000167024609")]
    public void Knows_a_tracked_job_by_the_job_id_in_another_link(string trackedUrl, string externalId)
    {
        var job = new Job { Company = "Acme", Role = "Backend Engineer (Payments)", Url = trackedUrl };
        var tracked = new TrackedJobs([job]);

        Assert.Equal(job.Id, tracked.Find("Acme, Inc.", "Backend Engineer", "https://board.example/x", externalId)?.Id);
        Assert.Null(tracked.Find("Acme, Inc.", "Backend Engineer", "https://board.example/x", "9999999999"));
    }

    [Fact]
    public void A_number_in_another_companys_link_is_not_the_same_job()
    {
        var tracked = new TrackedJobs([new Job { Company = "Other", Role = "Dev", Url = "https://www.linkedin.com/jobs/view/4000000002" }]);
        Assert.Null(tracked.Find("Acme", "Dev", "https://board.example/x", "4000000002"));
    }

    [Theory]
    [InlineData("Acme, Inc.")]
    [InlineData("Acme Ltd.")]
    [InlineData("ACME (a Contoso company)")]
    public void Knows_a_company_written_differently(string name)
    {
        var job = new Job { Company = "Acme", Role = "C# Developer" };
        var tracked = new TrackedJobs([job]);
        Assert.Equal(job.Id, tracked.Find(name, "C# Developer", null)?.Id);
        Assert.Null(tracked.Find(name, "C++ Developer", null));
        Assert.Null(tracked.Find("Acme Labs", "C# Developer", null));
    }
}
