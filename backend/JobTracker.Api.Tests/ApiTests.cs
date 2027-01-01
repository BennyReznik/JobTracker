using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace JobTracker.Api.Tests;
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
    public async Task Says_it_is_Job_Tracker_so_a_second_copy_can_open_it()
    {
        var app = await _http.GetFromJsonAsync<JsonObject>("/api/app");
        Assert.Equal("JobTracker", (string?)app!["name"]);
    }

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
    public async Task When_to_remind_about_jobs_without_a_response_is_a_setting()
    {
        async Task<int> Days() => (int)(await _http.GetFromJsonAsync<JsonObject>("/api/settings"))!["remindAfterDays"]!;
        Task<HttpResponseMessage> Save(object settings) => _http.PutAsJsonAsync("/api/settings", settings);

        Assert.Equal(14, await Days());
        (await Save(new { leaveFrom = "08:00", leaveTo = "09:00", remindAfterDays = 0 })).EnsureSuccessStatusCode();
        Assert.Equal(0, await Days());
        (await Save(new { leaveFrom = "08:00", leaveTo = "09:00", remindAfterDays = 21 })).EnsureSuccessStatusCode();
        (await Save(new { leaveFrom = "07:00", leaveTo = "09:00" })).EnsureSuccessStatusCode();
        Assert.Equal(21, await Days());   // left out: kept
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(new { leaveFrom = "08:00", leaveTo = "09:00", remindAfterDays = -1 })).StatusCode);
    }

    [Fact]
    public async Task Remind_me_later_is_kept_when_the_job_is_edited()
    {
        async Task<JsonObject> Add() => (await (await _http.PostAsJsonAsync("/api/jobs", NewJob())).Content.ReadFromJsonAsync<JsonObject>())!;
        var (job, other) = (await Add(), await Add());
        var id = (string)job["id"]!;

        (await _http.PostAsJsonAsync("/api/jobs/remind-later", new { ids = new[] { id } })).EnsureSuccessStatusCode();

        var later = (await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}"))!;
        Assert.NotNull(later["remindFrom"]);
        Assert.Equal((string?)job["updatedUtc"]!.ToString().TrimEnd('Z'), later["updatedUtc"]!.ToString().TrimEnd('Z'));
        Assert.Null((await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{other["id"]}"))!["remindFrom"]);

        await _http.PutAsJsonAsync($"/api/jobs/{id}", NewJob());
        await CallTool("update_job", new { id, notesAppend = "Still waiting." });
        Assert.Equal((string?)later["remindFrom"], (string?)(await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}"))!["remindFrom"]);
    }

    [Fact]
    public async Task Jobs_without_a_response_are_closed_together_but_not_one_that_was_answered()
    {
        async Task<string> Add(string status) =>
            (string)(await (await _http.PostAsJsonAsync("/api/jobs", NewJob(status: status))).Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
        async Task<string?> Status(string id) => (string?)(await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{id}"))!["status"];
        var (waiting, answered, other) = (await Add("applied"), await Add("interviewing"), await Add("applied"));

        var closed = await _http.PostAsJsonAsync("/api/jobs/no-response", new { ids = new[] { waiting, answered } });

        closed.EnsureSuccessStatusCode();
        Assert.Equal(2, (await closed.Content.ReadFromJsonAsync<JsonArray>())!.Count);
        Assert.Equal("noResponse", await Status(waiting));
        Assert.Equal("interviewing", await Status(answered));
        Assert.Equal("applied", await Status(other));
    }

    [Fact]
    public async Task Profile_round_trip()
    {
        await _http.PutAsJsonAsync("/api/profile", new { profile = "  I live in Springfield.  " });
        var profile = await _http.GetFromJsonAsync<JsonObject>("/api/profile");
        Assert.Equal("I live in Springfield.", (string?)profile!["profile"]);
    }

    private async Task<JsonArray> Resumes() => (await _http.GetFromJsonAsync<JsonArray>("/api/resumes"))!;

    private Task<HttpResponseMessage> Upload(string fileName, byte[] content, string query = "") =>
        _http.PostAsync("/api/resumes/upload" + query, new MultipartFormDataContent { { new ByteArrayContent(content), "file", fileName } });

    [Fact]
    public async Task Resumes_are_uploaded_pasted_changed_and_removed()
    {
        Assert.Empty(await Resumes());

        var uploaded = await Upload("Backend.txt", Encoding.UTF8.GetBytes("Dana Example\nSenior Backend Engineer\nC# .NET AWS"));
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var resume = (await uploaded.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Backend", (string?)resume["name"]);
        Assert.Equal(8, (int)resume["words"]!);
        var id = (string?)resume["id"];

        await _http.PostAsJsonAsync("/api/resumes", new { name = "Full stack", text = "Pasted resume text" });
        Assert.Equal(["Backend.txt", "Pasted text"], (await Resumes()).Select(r => (string?)r!["fileName"]));

        // A new file keeps the name.
        Assert.Equal(HttpStatusCode.OK, (await Upload("v2.txt", Encoding.UTF8.GetBytes("Newer"), $"?replace={id}")).StatusCode);
        Assert.Equal(("Backend", "v2.txt", "Newer"), (await Resumes())[0] is { } r ? ((string?)r["name"], (string?)r["fileName"], (string?)r["text"]) : default);
        Assert.Equal(HttpStatusCode.NotFound, (await Upload("v3.txt", [65], $"?replace={Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/resumes/{Guid.NewGuid()}", new { name = "x" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/resumes/{id}")).StatusCode);
        Assert.Equal(["Full stack"], (await Resumes()).Select(r => (string?)r!["name"]));
    }

    [Fact]
    public async Task Bad_resumes_get_a_readable_message()
    {
        async Task Refused(HttpResponseMessage response, string why)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(why, (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["detail"]);
        }
        await Refused(await _http.PostAsJsonAsync("/api/resumes", new { name = "Backend", text = "   " }), "No text");
        await Refused(await Upload("resume.doc", [1, 2, 3]), ".docx");
        await _http.PostAsJsonAsync("/api/resumes", new { name = "Backend", text = "C#" });
        await Refused(await _http.PostAsJsonAsync("/api/resumes", new { name = "backend", text = "Go" }), "already a resume called");
    }

    [Fact]
    public async Task A_job_remembers_the_resume_sent_through_a_new_name_and_after_it_is_removed()
    {
        var resume = (await (await _http.PostAsJsonAsync("/api/resumes", new { name = "Backend", text = "C#" })).Content.ReadFromJsonAsync<JsonObject>())!;
        var job = (await (await _http.PostAsJsonAsync("/api/jobs", new { company = "Acme", role = "Dev", status = "applied", resume = "Backend" })).Content.ReadFromJsonAsync<JsonObject>())!;
        async Task<JsonObject> Job() => (await _http.GetFromJsonAsync<JsonObject>($"/api/jobs/{job["id"]}"))!;

        await _http.PutAsJsonAsync($"/api/resumes/{resume["id"]}", new { name = "Platform" });
        Assert.Equal("Platform", (string?)(await Job())["resume"]);
        Assert.Equal("C#", (string?)(await Resumes())[0]!["text"]);
        // The list keeps its order.
        Assert.Equal(((string)job["updatedUtc"]!).TrimEnd('Z'), ((string)(await Job())["updatedUtc"]!).TrimEnd('Z'));

        await _http.DeleteAsync($"/api/resumes/{resume["id"]}");
        Assert.Equal("Platform", (string?)(await Job())["resume"]);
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
        string[] expected =
        [
            "add_found_job", "add_job", "get_job", "get_profile", "get_resume", "list_found_jobs", "list_jobs",
            "skip_found_job", "update_job", "watch_company",
        ];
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
    public async Task The_AI_app_finds_a_tracked_job_written_another_way()
    {
        await CallTool("add_job", new { company = "Best For You Organics", role = "Developer" });
        await CallTool("add_job", new { company = "Bellows and Sons", role = "Back-End Engineer" });

        foreach (var query in new[] { "BestForYou", "best for you", "Bellows & Sons", "backend" })
        {
            var (found, _) = await CallTool("list_jobs", new { query });
            Assert.Equal(1, (int)JsonNode.Parse(found)!["matching"]!);
        }
        // An empty answer says that it proves nothing.
        var (none, _) = await CallTool("list_jobs", new { query = "Northwind" });
        var empty = JsonNode.Parse(none)!;
        Assert.Equal((2, 0), ((int)empty["total"]!, (int)empty["matching"]!));
        Assert.Contains("another spelling", (string)empty["note"]!);
    }

    [Fact]
    public async Task The_AI_app_is_told_when_there_are_more_jobs_than_listed()
    {
        foreach (var n in Enumerable.Range(1, 103))
            (await _http.PostAsJsonAsync("/api/jobs", new { company = $"Acme {n}", role = "Dev", status = "applied" })).EnsureSuccessStatusCode();

        var first = JsonNode.Parse((await CallTool("list_jobs", new { })).Text)!;
        Assert.Equal((103, 100), ((int)first["total"]!, first["jobs"]!.AsArray().Count));
        Assert.Contains("skip=100", (string)first["note"]!);

        var rest = JsonNode.Parse((await CallTool("list_jobs", new { skip = 100 })).Text)!;
        Assert.Equal(["Acme 3", "Acme 2", "Acme 1"], rest["jobs"]!.AsArray().Select(j => (string)j!["company"]!));
        Assert.Null(rest["note"]);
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
        Assert.Empty(p["resumes"]!.AsArray());

        var (noResume, _) = await CallTool("get_resume", new { });
        Assert.Contains("hasn't added a resume", noResume);

        await _http.PostAsJsonAsync("/api/resumes", new { name = "Backend", text = "Dana Example, C#" });
        await _http.PostAsJsonAsync("/api/resumes", new { name = "Full stack", text = "Dana Example, Angular" });
        (profile, _) = await CallTool("get_profile", new { });
        Assert.Equal(["Backend", "Full stack"], JsonNode.Parse(profile)!["resumes"]!.AsArray().Select(r => (string?)r));

        var (both, _) = await CallTool("get_resume", new { });
        Assert.Contains("Resume \"Backend\"", both);
        Assert.Contains("Dana Example, C#", both);
        Assert.Contains("Dana Example, Angular", both);
        var (one, _) = await CallTool("get_resume", new { name = "full stack" });
        Assert.DoesNotContain("C#", one);
        var (unknown, unknownError) = await CallTool("get_resume", new { name = "Data" });
        Assert.True(unknownError);
        Assert.Contains("\"Backend\", \"Full stack\"", unknown);
    }

    [Fact]
    public async Task The_connector_records_the_resume_sent()
    {
        await _http.PostAsJsonAsync("/api/resumes", new { name = "Backend", text = "C#" });
        async Task<JsonObject> Job() => (JsonObject)(await _http.GetFromJsonAsync<JsonArray>("/api/jobs"))!.Single()!;

        var (wrong, isError) = await CallTool("add_job", new { company = "Acme", role = "Dev", resume = "Bakcend" });
        Assert.True(isError);
        Assert.Contains("\"Backend\"", wrong);

        await CallTool("add_job", new { company = "Acme", role = "Dev", resume = "backend" });
        Assert.Equal("Backend", (string?)(await Job())["resume"]);
        var id = (string?)(await Job())["id"];

        // Still the job's own after the resume is gone.
        await _http.DeleteAsync($"/api/resumes/{(await Resumes())[0]!["id"]}");
        var (same, sameError) = await CallTool("update_job", new { id, resume = "Backend" });
        Assert.False(sameError, same);
        var (cleared, _) = await CallTool("update_job", new { id, resume = "" });
        Assert.Contains("resume", cleared);
        Assert.Null((string?)(await Job())["resume"]);
    }
}
