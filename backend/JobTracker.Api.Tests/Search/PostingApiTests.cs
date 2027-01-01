using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobTracker.Api.Connector;
using JobTracker.Api.Data;
using JobTracker.Api.Models;
using JobTracker.Api.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobTracker.Api.Tests.Search;

/// <summary>The match percentage of tracked jobs, through the API: where the posting's text comes from and what replaces it.</summary>
public class PostingApiTests : IAsyncLifetime
{
    private const string Full = "Requirements:\nC#\nDocker\nRedis";
    private const string Half = "Requirements:\nC#\nDocker\nKafka\nTerraform";

    private readonly AppFactory _app = new();
    private readonly Links _links = new();
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _http = _app.CreateClient();
        await _http.PostAsJsonAsync("/api/resumes", new { name = "Main", text = "Backend developer. C#, Docker, Redis." });
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Add(string? url = null, string status = "applied", string company = "Acme")
    {
        var response = await _http.PostAsJsonAsync("/api/jobs", new { company, role = "Backend Engineer", status, url });
        return (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
    }

    private async Task<JsonObject> Posting(string id) => (await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}/posting"))!;

    private async Task<JsonNode?> Card(string id) => (await _http.GetFromJsonAsync<JsonObject>("/api/jobs/matches"))!["matches"]![id];

    private async Task<int?> Percent(string id) => (int?)(await Card(id))?["percent"];

    private Task Paste(string id, string text) => _http.PutAsJsonAsync($"/api/jobs/{id}/posting", new { text });

    private async Task ReadLinks()
    {
        using var filler = new PostingFiller(_app.Services.GetRequiredService<IServiceScopeFactory>(), _links,
            NullLogger<PostingFiller>.Instance, runOnTimer: false) { Pause = TimeSpan.Zero };
        await filler.ReadMissingAsync(default);
    }

    private async Task WithDb(Func<AppDbContext, Task> use)
    {
        using var scope = _app.Services.CreateScope();
        await use(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task ADayLater() => WithDb(db => db.JobPostings.ExecuteUpdateAsync(s => s.SetProperty(p => p.UpdatedUtc, DateTime.UtcNow.AddDays(-2))));

    [Fact]
    public async Task A_pasted_posting_gives_the_percentage_and_leaves_the_job_as_it_was()
    {
        var id = await Add();
        Assert.Null(await Percent(id));
        Assert.Equal("noDescription", (string?)(await Posting(id))["match"]!["why"]);
        var before = await _http.GetStringAsync($"/api/jobs/{id}");

        await Paste(id, Half);

        Assert.Equal(50, await Percent(id));
        var posting = await Posting(id);
        Assert.Equal(Half, (string?)posting["text"]);
        Assert.Equal(["Kafka", "Terraform"], posting["match"]!["missing"]!.AsArray().Select(s => (string)s!).Order());
        Assert.Equal(before, await _http.GetStringAsync($"/api/jobs/{id}"));

        await Paste(id, Full);
        Assert.Equal(100, await Percent(id));
        await Paste(id, "  ");
        Assert.Null(await Percent(id));
    }

    [Fact]
    public async Task Without_a_resume_there_are_no_percentages()
    {
        var id = await Add();
        await Paste(id, Full);
        await _http.DeleteAsync($"/api/resumes/{(await _http.GetFromJsonAsync<JsonArray>("/api/resumes"))![0]!["id"]}");
        Assert.Null(await Percent(id));
        Assert.Equal("noResume", (string?)(await Posting(id))["match"]!["why"]);
    }

    [Fact]
    public async Task With_several_resumes_the_best_one_counts_or_the_one_sent()
    {
        await _http.PostAsJsonAsync("/api/resumes", new { name = "Platform", text = "Backend developer. C#, Docker, Kafka, Terraform." });
        var id = await Add();
        await Paste(id, Half);
        Assert.Equal((100, "Platform"), ((int)(await Card(id))!["percent"]!, (string?)(await Card(id))!["resume"]));

        await _http.PutAsJsonAsync($"/api/jobs/{id}", new { company = "Acme", role = "Backend Engineer", status = "applied", resume = "Main" });
        Assert.Equal((50, "Main"), ((int)(await Card(id))!["percent"]!, (string?)(await Card(id))!["resume"]));
        var match = (await Posting(id))["match"]!;
        Assert.True((bool)match["sent"]!);
        Assert.Equal(["Platform", "Main"], match["resumes"]!.AsArray().Select(r => (string?)r!["name"]));
    }

    [Fact]
    public async Task A_link_is_read_once_and_skipped_jobs_are_left_alone()
    {
        _links.Texts["https://acme.example/1"] = Full;
        _links.Texts["https://acme.example/2"] = Full;
        var applied = await Add("https://acme.example/1");
        var skipped = await Add("https://acme.example/2", "skipped");
        await Add();

        await ReadLinks();
        await ADayLater();
        await ReadLinks();

        Assert.Equal(["https://acme.example/1"], _links.Read);
        Assert.Equal(100, await Percent(applied));
        Assert.Null(await Percent(skipped));
    }

    [Fact]
    public async Task A_link_without_a_posting_is_tried_three_times_a_day_apart()
    {
        var id = await Add("https://acme.example/gone");
        Assert.False((bool)(await Posting(id))["linkFailed"]!);
        await ReadLinks();
        await ReadLinks();
        Assert.Single(_links.Read);
        Assert.True((bool)(await Posting(id))["linkFailed"]!);

        for (var i = 0; i < 4; i++)
        {
            await ADayLater();
            await ReadLinks();
        }
        Assert.Equal(3, _links.Read.Count);
    }

    [Fact]
    public async Task A_changed_link_is_read_again_but_never_over_what_the_user_pasted()
    {
        _links.Texts["https://acme.example/old"] = Half;
        _links.Texts["https://acme.example/new"] = Full;
        var id = await Add("https://acme.example/old");
        await ReadLinks();
        Assert.Equal(50, await Percent(id));

        Task Link(string url) => _http.PutAsJsonAsync($"/api/jobs/{id}", new { company = "Acme", role = "Backend Engineer", status = "applied", url });
        await Link("https://acme.example/new");
        await ReadLinks();
        Assert.Equal(100, await Percent(id));

        await Paste(id, Half);
        await Link("https://acme.example/old-again");
        await ReadLinks();
        Assert.Equal(50, await Percent(id));
        Assert.Equal(2, _links.Read.Count);
    }

    [Fact]
    public async Task A_removed_text_is_not_read_from_the_link_again()
    {
        _links.Texts["https://acme.example/1"] = Full;
        var id = await Add("https://acme.example/1");
        await ReadLinks();
        await Paste(id, "");
        await ADayLater();
        await ReadLinks();
        Assert.Null(await Percent(id));
    }

    [Fact]
    public async Task Deleting_the_job_deletes_its_posting()
    {
        var id = await Add();
        await Paste(id, Full);
        await _http.DeleteAsync($"/api/jobs/{id}");
        await WithDb(async db => Assert.Empty(await db.JobPostings.ToListAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/jobs/{id}/posting")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/jobs/{id}/posting", new { text = Full })).StatusCode);
    }

    [Fact]
    public async Task A_watched_board_gives_the_posting_of_a_job_already_tracked()
    {
        var known = await Add();
        var pasted = await Add(company: "Globex");
        await Paste(pasted, Half);
        await WithDb(async db =>
        {
            var tracked = new TrackedJobs(await db.Jobs.ToListAsync());
            foreach (var name in new[] { "Acme", "Globex" })
            {
                var company = new WatchedCompany { Name = name, Slug = name };
                db.WatchedCompanies.Add(company);
                await db.SaveChangesAsync();
                var board = new BoardRead(name, [new("1", "Backend Engineer", null, null, "https://boards.example/1", null, Full)]);
                await JobWatcher.ApplyAsync(db, company, board, tracked, default);
            }
        });
        Assert.Equal(100, await Percent(known));
        Assert.Equal(50, await Percent(pasted));
    }

    [Fact]
    public async Task A_job_tracked_from_the_board_takes_its_posting_along()
    {
        Guid found = default;
        await WithDb(async db =>
        {
            var company = new WatchedCompany { Name = "Acme", Slug = "acme" };
            var job = new FoundJob { WatchedCompanyId = company.Id, ExternalId = "1", Company = "Acme", Role = "Backend Engineer", Url = "https://boards.example/1" };
            job.SetDescription(Full);
            db.AddRange(company, job);
            await db.SaveChangesAsync();
            found = job.Id;
        });
        var tracked = await (await _http.PostAsJsonAsync($"/api/search/found/{found}/applied", new { resume = "main" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(100, await Percent((string)tracked!["id"]!));
        Assert.Equal("Main", (string?)tracked["resume"]);
        await ReadLinks();
        Assert.Empty(_links.Read);
    }

    [Fact]
    public async Task The_ai_connector_saves_the_posting_with_the_job()
    {
        await WithDb(async db =>
        {
            var resumes = _app.Services.GetRequiredService<JobTracker.Api.Profile.ResumeStore>();
            await JobMcpTools.AddJob(db, resumes, "Acme", "Backend Engineer", posting: Half);
            var id = (await db.Jobs.SingleAsync()).Id.ToString();
            Assert.Equal(50, await Percent(id));
            Assert.Contains("posting", await JobMcpTools.UpdateJob(db, resumes, id, posting: Full));
            Assert.Equal(100, await Percent(id));
            Assert.Equal("Nothing changed.", await JobMcpTools.UpdateJob(db, resumes, id));
        });
    }

    private sealed class Links : IPostingReader
    {
        public Dictionary<string, string> Texts { get; } = [];
        public List<string> Read { get; } = [];

        public Task<string?> ReadAsync(string url, string role, CancellationToken ct)
        {
            Read.Add(url);
            return Task.FromResult(Texts.GetValueOrDefault(url));
        }
    }
}
