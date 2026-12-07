using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace JobTracker.Api.Tests;

/// <summary>Starts the real app with an empty data folder of its own.</summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    public TempDir Data { get; } = new();

    /// <summary>The programs the chat runs. Never the real AI tools in tests: missing files unless a test sets a stand-in.</summary>
    public string ClaudePath { get; set; }
    public string CopilotPath { get; set; }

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
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Data.Dispose();
    }
}

public class ApiTests : IAsyncLifetime
{
    private readonly AppFactory _app = new();
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        _http = _app.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static object NewJob(string company = "Acme", string status = "applied") => new
    {
        company,
        role = "Backend Engineer",
        status,
        applied = "2026-12-01",
        location = "Springfield",
        carMin = 15,
        carMax = 25,
        notes = "Hybrid, 2 office days.",
    };

    [Fact]
    public async Task Starts_with_no_jobs_and_default_settings()
    {
        Assert.Equal("[]", await _http.GetStringAsync("/api/jobs"));
        var settings = await _http.GetFromJsonAsync<JsonObject>("/api/settings");
        Assert.Equal("08:00", (string?)settings!["leaveFrom"]);
        Assert.Equal("09:00", (string?)settings["leaveTo"]);
    }

    [Fact]
    public async Task Add_read_update_and_delete_a_job()
    {
        var created = await _http.PostAsJsonAsync("/api/jobs", NewJob());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = (string)job["id"]!;
        Assert.Equal("applied", (string?)job["status"]);
        Assert.Equal($"/api/jobs/{id}", created.Headers.Location?.OriginalString);

        var read = await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}");
        Assert.Equal("Acme", (string?)read!["company"]);
        Assert.Equal("2026-12-01", (string?)read["applied"]);

        var updated = await _http.PutAsJsonAsync($"/api/jobs/{id}", NewJob(status: "skipped"));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("skipped", (string?)(await updated.Content.ReadFromJsonAsync<JsonObject>())!["status"]);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/jobs/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/jobs/{id}")).StatusCode);
    }

    [Fact]
    public async Task Saving_an_old_copy_does_not_overwrite_what_the_AI_app_changed()
    {
        var created = (await (await _http.PostAsJsonAsync("/api/jobs", NewJob())).Content.ReadFromJsonAsync<JsonObject>())!;
        var id = (string)created["id"]!;
        var opened = (string)created["updatedUtc"]!; // the version the Edit window opened

        // Meanwhile the AI app updates the job.
        var (_, aiError) = await CallTool("update_job", new { id, status = "interviewing" });
        Assert.False(aiError);

        Task<HttpResponseMessage> Save(string? version, string status)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, $"/api/jobs/{id}") { Content = JsonContent.Create(NewJob(status: status)) };
            if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            return _http.SendAsync(request);
        }

        // Saving the old copy is refused, and the reply carries the AI app's version.
        var stale = await Save(opened, "skipped");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var latest = (await stale.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("interviewing", (string?)latest["status"]);
        Assert.Equal("interviewing", (string?)(await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}"))!["status"]);

        // Saving with the latest version goes through ("Save mine anyway").
        var fresh = await Save((string)latest["updatedUtc"]!, "skipped");
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal("skipped", (string?)(await fresh.Content.ReadFromJsonAsync<JsonObject>())!["status"]);

        // Without a version (older pages, scripts), saves go through as before.
        Assert.Equal(HttpStatusCode.OK, (await Save(null, "rejected")).StatusCode);
    }

    [Fact]
    public async Task The_list_shows_the_most_recently_changed_job_first()
    {
        await _http.PostAsJsonAsync("/api/jobs", NewJob("First"));
        await _http.PostAsJsonAsync("/api/jobs", NewJob("Second"));

        var jobs = (await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!;

        Assert.Equal(["Second", "First"], jobs.Select(j => (string?)j!["company"]));
    }

    [Fact]
    public async Task A_job_needs_a_company_or_a_role()
    {
        var response = await _http.PostAsJsonAsync("/api/jobs", new { company = " ", role = "", status = "applied" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Company or role", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Commute_minutes_are_checked_for_the_page_and_the_AI_app()
    {
        var response = await _http.PostAsJsonAsync("/api/jobs", new { company = "Acme", status = "applied", carMin = 45, carMax = 20 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Car max (20 min) is less than car min (45 min).", await response.Content.ReadAsStringAsync());

        var (message, isError) = await CallTool("add_job", new { company = "Acme", role = "Engineer", transitMin = -10 });
        Assert.True(isError);
        Assert.Contains("Transit minutes must be between 0 and 1440.", message);
        Assert.Empty((await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!);
    }

    [Fact]
    public async Task Unknown_jobs_are_not_found()
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/jobs/{id}", NewJob())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/jobs/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("07:30", "08:15", HttpStatusCode.OK)]
    [InlineData("7:30", "08:15", HttpStatusCode.BadRequest)]
    [InlineData("07:30", "soon", HttpStatusCode.BadRequest)]
    public async Task The_leave_home_window_must_be_HH_mm(string from, string to, HttpStatusCode expected)
    {
        var response = await _http.PutAsJsonAsync("/api/settings", new { leaveFrom = from, leaveTo = to });
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Profile_round_trip()
    {
        await _http.PutAsJsonAsync("/api/profile", new { profile = "  I live in Springfield.  " });
        var profile = await _http.GetFromJsonAsync<JsonObject>("/api/profile");
        Assert.Equal("I live in Springfield.", (string?)profile!["profile"]);
    }

    [Fact]
    public async Task Resume_upload_paste_and_remove()
    {
        Assert.False((bool)(await _http.GetFromJsonAsync<JsonObject>("/api/resume"))!["hasResume"]!);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Dana Example\nSenior Backend Engineer\nC# .NET AWS"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "resume.txt");
        var uploaded = await _http.PostAsync("/api/resume/upload", form);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var resume = (await uploaded.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("resume.txt", (string?)resume["fileName"]);
        Assert.Equal(8, (int)resume["words"]!);

        // Pasted text without a file name is labelled as such; the page sends the current name when editing.
        var pasted = await _http.PutAsJsonAsync("/api/resume", new { text = "Pasted resume text" });
        Assert.Equal("Pasted text", (string?)(await pasted.Content.ReadFromJsonAsync<JsonObject>())!["fileName"]);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync("/api/resume")).StatusCode);
        Assert.False((bool)(await _http.GetFromJsonAsync<JsonObject>("/api/resume"))!["hasResume"]!);
    }

    [Fact]
    public async Task Bad_resumes_get_a_readable_message()
    {
        var empty = await _http.PutAsJsonAsync("/api/resume", new { text = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([1, 2, 3]), "file", "resume.doc");
        var old = await _http.PostAsync("/api/resume/upload", form);
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        Assert.Contains(".docx", (string?)(await old.Content.ReadFromJsonAsync<JsonObject>())!["detail"]);
    }

    [Fact]
    public async Task Another_website_cannot_change_data()
    {
        var foreign = new HttpRequestMessage(HttpMethod.Post, "/api/jobs") { Content = JsonContent.Create(NewJob()) };
        foreign.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(foreign)).StatusCode);

        var own = new HttpRequestMessage(HttpMethod.Post, "/api/jobs") { Content = JsonContent.Create(NewJob()) };
        own.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Created, (await _http.SendAsync(own)).StatusCode);

        Assert.Single((await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!);
    }

    [Fact]
    public async Task Other_host_names_are_refused()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
        request.Headers.Host = "attacker.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.SendAsync(request)).StatusCode);
    }

    // ---- the AI connector (MCP over HTTP) ----

    private int _rpcId;

    private async Task<JsonNode> Mcp(string method, object? @params = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = ++_rpcId, method, @params = @params ?? new { } }),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        // The reply may come as a server-sent event ("data: {...}") or as plain JSON.
        var json = body.Split('\n').FirstOrDefault(l => l.StartsWith("data:"))?["data:".Length..] ?? body;
        return JsonNode.Parse(json)!;
    }

    private async Task<(string Text, bool IsError)> CallTool(string name, object args)
    {
        var reply = await Mcp("tools/call", new { name, arguments = args });
        var result = reply["result"]!;
        return ((string)result["content"]![0]!["text"]!, (bool?)result["isError"] ?? false);
    }

    [Fact]
    public async Task The_connector_lists_its_tools_and_prompts()
    {
        var tools = (await Mcp("tools/list"))["result"]!["tools"]!.AsArray().Select(t => (string?)t!["name"]).ToList();
        string[] expected = ["add_job", "get_job", "get_profile", "get_resume", "list_jobs", "update_job"];
        Assert.Equal(expected, tools.Order());

        var prompts = (await Mcp("prompts/list"))["result"]!["prompts"]!.AsArray().Select(p => (string?)p!["name"]).ToList();
        Assert.Contains("job-fit", prompts);
        Assert.Contains("cover-letter", prompts);
    }

    [Fact]
    public async Task Using_the_connector_marks_the_AI_app_as_connected()
    {
        Assert.False((bool)(await _http.GetFromJsonAsync<JsonObject>("/api/ai/status"))!["connected"]!);
        await Mcp("tools/list");
        Assert.True((bool)(await _http.GetFromJsonAsync<JsonObject>("/api/ai/status"))!["connected"]!);
    }

    [Fact]
    public async Task The_AI_app_adds_and_updates_a_job()
    {
        var (added, addError) = await CallTool("add_job", new { company = "Fabrikam", role = "Senior Platform Engineer", location = "Springfield" });
        Assert.False(addError, added);
        Assert.Contains("wishlist", added);

        var jobs = (await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!;
        var id = (string)jobs.Single()!["id"]!;

        var (updated, updateError) = await CallTool("update_job", new { id, status = "applied", applied = "2026-11-20", notesAppend = "Applied with resume only." });
        Assert.False(updateError, updated);
        Assert.Contains("status", updated);

        var job = await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}");
        Assert.Equal("applied", (string?)job!["status"]);
        Assert.Equal("2026-11-20", (string?)job["applied"]);
        Assert.Equal("Applied with resume only.", (string?)job["notes"]);
    }

    [Fact]
    public async Task The_connector_explains_bad_input()
    {
        var (badStatus, isError) = await CallTool("add_job", new { company = "Acme", role = "Dev", status = "ghosted" });
        Assert.True(isError);
        Assert.Contains("status must be one of", badStatus);

        var (missing, missingError) = await CallTool("update_job", new { id = Guid.NewGuid().ToString(), status = "applied" });
        Assert.True(missingError);
        Assert.Contains("list_jobs", missing);
    }

    [Fact]
    public async Task The_connector_reads_the_profile_and_resume()
    {
        await _http.PutAsJsonAsync("/api/profile", new { profile = "I live in Springfield." });
        var (profile, _) = await CallTool("get_profile", new { });
        var p = JsonNode.Parse(profile)!;
        Assert.Equal("I live in Springfield.", (string?)p["profile"]);
        Assert.False((bool)p["hasResume"]!);

        var (noResume, _) = await CallTool("get_resume", new { });
        Assert.Contains("hasn't added a resume", noResume);

        await _http.PutAsJsonAsync("/api/resume", new { fileName = "cv.txt", text = "Dana Example, C#" });
        var (resume, _) = await CallTool("get_resume", new { });
        Assert.Contains("Dana Example, C#", resume);
        Assert.Contains("cv.txt", resume);
    }
}
