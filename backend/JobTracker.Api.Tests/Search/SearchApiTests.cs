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

    private async Task<JsonArray> Found() => (await _http.GetFromJsonAsync<JsonArray>("/api/search/found"))!;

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
    public async Task Only_jobs_matching_the_search_and_not_tracked_are_found()
    {
        var settings = await _http.PutAsJsonAsync("/api/search/settings",
            new { keywords = "engineer ,, backend", locations = "Springfield", exclude = "intern", checkEveryHours = 12 });
        var saved = await settings.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("engineer, backend", (string?)saved!["keywords"]);
        Assert.Equal(12, (int)saved["checkEveryHours"]!);
        await _http.PostAsJsonAsync("/api/jobs", new { company = "Acme", role = "Platform Engineer", status = "skipped" });
        _boards.Jobs =
        [
            Job("a1", "Backend Engineer"),
            Job("a2", "Engineer Intern"),
            Job("a3", "Backend Engineer", "Tel Aviv, Israel"),
            Job("a4", "Office Manager"),
            Job("a5", "Platform Engineer"),
        ];

        await Watch();

        Assert.Equal(["a1"], (await Found()).Select(f => ((string)f!["url"]!).Split('/')[^1]));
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

    /// <summary>A job board that lists the test's jobs for every company; the link's first path part is the company.</summary>
    private sealed class FakeBoards : IJobBoardReader, IBoardDetector
    {
        public List<BoardJob> Jobs { get; set; } = [];
        public HashSet<string> Failing { get; } = [];
        public string? DetectError { get; set; }

        public Task<BoardRead> ReadAsync(JobBoardKind board, string slug, CancellationToken ct) =>
            Failing.Contains(slug)
                ? throw new BoardException("The board is down.")
                : Task.FromResult(new BoardRead(null, slug == "acme" ? Jobs.ToList() : []));

        public Task<BoardRef> DetectAsync(string input, CancellationToken ct) =>
            DetectError is { } error
                ? throw new BoardException(error)
                : Task.FromResult(BoardDetector.FromLink(new Uri(input)) ?? throw new BoardException(BoardDetector.Unsupported));
    }
}
