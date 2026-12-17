using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobTracker.Api.Models;
using JobTracker.Api.Search;

namespace JobTracker.Api.Tests.Search;

/// <summary>Watching companies and the Found inbox, through the API, with a stand-in job board.</summary>
public class SearchApiTests : IAsyncLifetime
{
    private readonly AppFactory _app = new();
    private readonly FakeBoards _boards = new();
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        _app.Boards = _boards;
        _app.Detector = _boards;
        _http = _app.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static BoardJob Job(string id, string role, string location = "Springfield, Israel") =>
        new(id, role, location, null, $"https://jobs.lever.co/acme/{id}", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), $"About the {role} role.");

    private async Task<JsonObject> Watch(string link = "https://jobs.lever.co/acme")
    {
        var response = await _http.PostAsJsonAsync("/api/search/companies", new { input = link });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private async Task<JsonObject> List(string query = "") => (await _http.GetFromJsonAsync<JsonObject>("/api/search/found" + query))!;

    private async Task<JsonArray> Found(string query = "") => (await List(query))["jobs"]!.AsArray();

    private static IEnumerable<string> Ids(JsonArray jobs) => jobs.Select(f => ((string)f!["url"]!).Split('/')[^1]);

    private async Task<string> FoundId(string role) =>
        (string)(await Found()).Single(f => (string?)f!["role"] == role)!["id"]!;

    [Fact]
    public async Task Watching_a_company_reads_its_board_into_the_inbox()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer"), Job("a2", "Data Engineer")];

        var result = await Watch();

        Assert.Equal(2, (int)result["newJobs"]!);
        Assert.Equal("Acme", (string?)result["company"]!["name"]);
        Assert.Equal("Lever", (string?)result["company"]!["boardLabel"]);
        Assert.Equal(2, (int)result["company"]!["lastJobCount"]!);
        var found = await Found();
        Assert.Equal(2, found.Count);
        Assert.Equal("Acme", (string?)found[0]!["company"]);
        Assert.Equal(2, (int)(await _http.GetFromJsonAsync<JsonObject>("/api/search/found/count"))!["count"]!);
    }

    [Fact]
    public async Task The_same_company_is_watched_once()
    {
        await Watch();
        var again = await _http.PostAsJsonAsync("/api/search/companies", new { input = "https://jobs.lever.co/acme/a1" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("already watched", await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_link_without_a_board_says_why()
    {
        _boards.DetectError = BoardDetector.Unsupported;
        var response = await _http.PostAsJsonAsync("/api/search/companies", new { input = "https://acme.example/careers" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(BoardDetector.Unsupported, (string?)problem!["detail"]);
    }

    [Fact]
    public async Task Every_job_is_kept_whatever_the_filter_except_those_already_tracked()
    {
        await _http.PutAsJsonAsync("/api/search/settings", new { keywords = "backend", locations = "Springfield", exclude = "" });
        await _http.PostAsJsonAsync("/api/jobs", new { company = "Acme", role = "Platform Engineer", status = "skipped" });
        _boards.Jobs = [Job("a1", "Backend Engineer"), Job("a2", "Office Manager", "Tel Aviv, Israel"), Job("a3", "Platform Engineer")];

        Assert.Equal(2, (int)(await Watch())["newJobs"]!);

        Assert.Equal(["a1", "a2"], Ids(await Found()).Order());
        // The number on the Found button follows the remembered filter.
        Assert.Equal(1, (int)(await _http.GetFromJsonAsync<JsonObject>("/api/search/found/count"))!["count"]!);

        // Checking again with a filter that matches nothing removes nothing.
        await _http.PutAsJsonAsync("/api/search/settings", new { keywords = "astronaut", locations = "", exclude = "" });
        await _http.PostAsync("/api/search/check", null);
        Assert.Equal(2, (await Found()).Count);
    }

    [Fact]
    public async Task Filters_the_list_when_it_is_read()
    {
        _boards.Jobs =
        [
            Job("a1", "Backend Engineer"),
            Job("a2", "Engineer Intern"),
            Job("a3", "Backend Engineer II", "Tel Aviv, Israel"),
            Job("a4", "Office Manager") with { Description = new string('x', 2000) + " knows C# too" },
        ];
        var company = (string)(await Watch())["company"]!["id"]!;

        Assert.Equal(["a1"], Ids(await Found("?keywords=backend,engineer&locations=Springfield&exclude=intern")));
        // Past the part of the description the page shows.
        Assert.Equal(["a4"], Ids(await Found("?keywords=C%23")));
        Assert.Equal(4, (await Found($"?companyId={company}")).Count);
        Assert.Empty(await Found($"?companyId={Guid.NewGuid()}"));

        var part = await List("?exclude=intern&take=2");
        Assert.Equal((4, 3, 2), ((int)part["total"]!, (int)part["matching"]!, part["jobs"]!.AsArray().Count));
        Assert.Null(part["jobs"]![0]!["description"]);
    }

    [Fact]
    public async Task Filters_by_one_or_several_companies()
    {
        var ids = new List<string>();
        foreach (var name in new[] { "acme", "globex", "initech" })
        {
            if (name == "acme") _boards.Jobs = [Job(name, "Engineer")];
            else _boards.OtherJobs[name] = [Job(name, "Engineer")];
            ids.Add((string)(await Watch($"https://jobs.lever.co/{name}"))["company"]!["id"]!);
        }

        Assert.Equal(["acme", "globex", "initech"], Ids(await Found()).Order());
        Assert.Equal(["globex"], Ids(await Found($"?companyId={ids[1]}")));
        var two = await List($"?companyId={ids[0]}&companyId={ids[2]}");
        Assert.Equal(["acme", "initech"], Ids(two["jobs"]!.AsArray()).Order());
        Assert.Equal(2, (int)two["total"]!);
    }

    [Fact]
    public async Task Filters_by_workplace_and_counts_the_jobs_that_do_not_say()
    {
        _boards.Jobs =
        [
            Job("a1", "Backend Engineer") with { Workplace = Workplace.Hybrid },
            Job("a2", "Data Engineer") with { Description = "This is a fully remote role." },
            Job("a3", "QA Engineer"),
            Job("a4", "Office Manager"),
        ];
        await Watch();

        var hybrid = await List("?workplace=hybrid&keywords=engineer");
        Assert.Equal(["a1"], Ids(hybrid["jobs"]!.AsArray()));
        Assert.Equal("hybrid", (string?)hybrid["jobs"]![0]!["workplace"]);
        Assert.Equal(1, (int)hybrid["notStated"]!);
        Assert.Equal(["a2"], Ids(await Found("?workplace=remote")));
        Assert.Equal(["a3", "a4"], Ids(await Found("?workplace=notStated")).Order());
        Assert.Equal(0, (int)(await List())["notStated"]!);

        // Remembered, and the number on the page switch follows it. Settings sent without it leave it as it is.
        await _http.PutAsJsonAsync("/api/search/settings", new { keywords = "", workplace = "Hybrid" });
        var saved = await (await _http.PutAsJsonAsync("/api/search/settings", new { keywords = "" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("hybrid", (string?)saved!["workplace"]);
        Assert.Equal(1, (int)(await _http.GetFromJsonAsync<JsonObject>("/api/search/found/count"))!["count"]!);
    }

    [Fact]
    public async Task Lists_the_newest_jobs_first()
    {
        DateTime Day(int d) => new(2026, 12, d, 0, 0, 0, DateTimeKind.Utc);
        _boards.Jobs = [Job("a1", "A") with { PostedUtc = Day(1) }, Job("a3", "B") with { PostedUtc = Day(3) }, Job("a2", "C") with { PostedUtc = Day(2) }];
        await Watch();
        Assert.Equal(["a3", "a2", "a1"], Ids(await Found()));
    }

    [Fact]
    public async Task Remembers_the_filter_tidied()
    {
        var response = await _http.PutAsJsonAsync("/api/search/settings",
            new { keywords = "engineer ,, backend", locations = "Springfield", exclude = "intern", checkEveryHours = 12 });
        var saved = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("engineer, backend", (string?)saved!["keywords"]);
        Assert.Equal(12, (int)saved["checkEveryHours"]!);
    }

    [Fact]
    public async Task Checking_again_adds_only_new_jobs_and_drops_those_that_left_the_board()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer"), Job("a2", "Data Engineer")];
        await Watch();

        _boards.Jobs = [Job("a2", "Data Engineer"), Job("a3", "QA Engineer")];
        var check = await (await _http.PostAsync("/api/search/check", null)).Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal(1, (int)check!["newJobs"]!);
        Assert.Equal(["QA Engineer", "Data Engineer"], (await Found()).Select(f => (string)f!["role"]!).Order().Reverse());
    }

    [Fact]
    public async Task A_board_that_fails_is_noted_and_the_others_are_still_read()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer")];
        await Watch("https://jobs.lever.co/acme");
        await Watch("https://jobs.lever.co/broken");

        _boards.Failing.Add("broken");
        _boards.Jobs = [Job("a1", "Backend Engineer"), Job("a9", "New Engineer")];
        var check = await (await _http.PostAsync("/api/search/check", null)).Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal(1, (int)check!["failed"]!);
        var companies = (await _http.GetFromJsonAsync<JsonArray>("/api/search/companies"))!;
        Assert.Equal("The board is down.", (string?)companies.Single(c => (string?)c!["name"] == "Broken")!["lastError"]);
        Assert.Null((string?)companies.Single(c => (string?)c!["name"] == "Acme")!["lastError"]);
        Assert.Contains(await Found(), f => (string?)f!["role"] == "New Engineer");
    }

    [Fact]
    public async Task Add_makes_it_a_Wishlist_job_and_it_is_not_found_again()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer")];
        await Watch();
        var id = await FoundId("Backend Engineer");

        var job = await (await _http.PostAsync($"/api/search/found/{id}/add", null)).Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal(("Acme", "Backend Engineer", "wishlist"), ((string?)job!["company"], (string?)job["role"], (string?)job["status"]));
        Assert.Equal("https://jobs.lever.co/acme/a1", (string?)job["url"]);
        Assert.Equal("Springfield, Israel", (string?)job["location"]);
        Assert.Contains("Found on Acme's Lever job board", (string?)job["notes"]);
        Assert.Contains("About the Backend Engineer role.", (string?)job["notes"]);
        Assert.Empty(await Found());

        await _http.PostAsync("/api/search/check", null);
        Assert.Empty(await Found());
        // Adding twice gives the same job.
        var again = await (await _http.PostAsync($"/api/search/found/{id}/add", null)).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal((string?)job["id"], (string?)again!["id"]);
        Assert.Single((await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!);
    }

    [Fact]
    public async Task Applied_puts_it_in_the_tracker_with_the_day()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer"), Job("a2", "Data Engineer")];
        await Watch();

        async Task<JsonObject> Applied(string id) =>
            (await (await _http.PostAsJsonAsync($"/api/search/found/{id}/applied", new { applied = "2026-12-15" })).Content.ReadFromJsonAsync<JsonObject>())!;
        var job = await Applied(await FoundId("Backend Engineer"));
        Assert.Equal(("applied", "2026-12-15"), ((string?)job["status"], (string?)job["applied"]));

        // Saved for later first: the same job becomes Applied.
        var id = await FoundId("Data Engineer");
        await _http.PostAsync($"/api/search/found/{id}/add", null);
        Assert.Equal("applied", (string?)(await Applied(id))["status"]);

        Assert.Empty(await Found());
        Assert.Equal(["applied", "applied"], (await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!.Select(j => (string?)j!["status"]));
    }

    [Fact]
    public async Task Shows_how_well_a_job_matches_the_resume_and_sorts_by_it()
    {
        _boards.Jobs =
        [
            Job("a1", "Backend Engineer") with { Description = "Java\nKafka\nDocker" },
            Job("a2", "Backend Engineer II") with { Description = "C#\nSQL\nDocker" },
            Job("a3", "Office Manager"),
        ];
        await Watch();
        Assert.False((bool)(await List())["hasResume"]!);
        Assert.Null((await Found())[0]!["match"]);

        await _http.PostAsJsonAsync("/api/resumes", new { name = "Main", text = "Backend developer: C#, SQL, Docker" });

        var list = await List("?sort=match");
        Assert.True((bool)list["hasResume"]!);
        Assert.Equal(["a2", "a1", "a3"], Ids(list["jobs"]!.AsArray()));
        Assert.Equal([100, 33, null], list["jobs"]!.AsArray().Select(j => (int?)j!["match"]));

        var details = (await _http.GetFromJsonAsync<JsonObject>($"/api/search/found/{await FoundId("Backend Engineer")}"))!;
        Assert.Equal("Java\nKafka\nDocker", (string?)details["description"]);
        Assert.Equal(33, (int)details["match"]!["percent"]!);
        Assert.Equal(["Docker"], details["match"]!["have"]!.AsArray().Select(s => (string?)s));
        Assert.Equal(["Java", "Kafka"], details["match"]!["missing"]!.AsArray().Select(s => (string?)s).Order());
    }

    [Fact]
    public async Task Opening_a_job_reads_a_description_the_list_did_not_have_and_keeps_it()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer") with { Description = null }];
        _boards.Description = "The whole story.";
        await Watch();
        var url = $"/api/search/found/{await FoundId("Backend Engineer")}";
        Assert.Equal("The whole story.", (string?)(await _http.GetFromJsonAsync<JsonObject>(url))!["description"]);

        _boards.Description = null;
        await _http.PostAsync("/api/search/check", null);
        Assert.Equal("The whole story.", (string?)(await _http.GetFromJsonAsync<JsonObject>(url))!["description"]);
    }

    [Fact]
    public async Task Skip_needs_a_reason_and_keeps_it_as_a_Skipped_job()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer")];
        await Watch();
        var id = await FoundId("Backend Engineer");

        var noReason = await _http.PostAsJsonAsync($"/api/search/found/{id}/skip", new { reason = " " });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var job = await (await _http.PostAsJsonAsync($"/api/search/found/{id}/skip", new { reason = "4 office days" }))
            .Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("skipped", (string?)job!["status"]);
        Assert.StartsWith("Skipped: 4 office days", (string?)job["notes"]);
        Assert.Empty(await Found());
    }

    [Fact]
    public async Task A_job_tracked_meanwhile_leaves_the_inbox_at_the_next_check()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer")];
        await Watch();
        await _http.PostAsJsonAsync("/api/jobs", new { company = "Acme", role = "Backend Engineer", status = "applied", url = "https://jobs.lever.co/acme/a1" });

        await _http.PostAsync("/api/search/check", null);

        Assert.Empty(await Found());
    }

    [Fact]
    public async Task Removing_a_company_removes_its_waiting_jobs_but_keeps_tracked_ones()
    {
        _boards.Jobs = [Job("a1", "Backend Engineer"), Job("a2", "Data Engineer")];
        var company = await Watch();
        await _http.PostAsync($"/api/search/found/{await FoundId("Backend Engineer")}/add", null);

        var removed = await _http.DeleteAsync($"/api/search/companies/{company["company"]!["id"]}");

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty(await Found());
        Assert.Empty((await _http.GetFromJsonAsync<JsonArray>("/api/search/companies"))!);
        Assert.Single((await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!);
    }

    [Fact]
    public async Task Unknown_found_jobs_are_not_found() =>
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/search/found/{Guid.NewGuid()}/add", null)).StatusCode);

    /// <summary>A job board that lists the jobs the test gives it; the link's first path part is the company.</summary>
    private sealed class FakeBoards : IJobBoardReader, IBoardDetector
    {
        public List<BoardJob> Jobs { get; set; } = [];
        /// <summary>The jobs of companies other than acme, by company.</summary>
        public Dictionary<string, List<BoardJob>> OtherJobs { get; } = [];
        public HashSet<string> Failing { get; } = [];
        public string? DetectError { get; set; }
        public string? Description { get; set; }

        public Task<string?> DescribeAsync(JobBoardKind board, string slug, string externalId, CancellationToken ct) => Task.FromResult(Description);

        public Task<BoardRead> ReadAsync(JobBoardKind board, string slug, CancellationToken ct) =>
            Failing.Contains(slug)
                ? throw new BoardException("The board is down.")
                : Task.FromResult(new BoardRead(null, slug == "acme" ? Jobs.ToList() : OtherJobs.GetValueOrDefault(slug, [])));

        public Task<BoardRef> DetectAsync(string input, CancellationToken ct) =>
            DetectError is { } error
                ? throw new BoardException(error)
                : Task.FromResult(BoardDetector.FromLink(new Uri(input)) ?? throw new BoardException(BoardDetector.Unsupported));
    }
}
