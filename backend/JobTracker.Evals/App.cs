using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace JobTracker.Evals;

/// <summary>
/// The real Job Tracker program, started on a free port with an empty data folder of its own. Every case gets a new one,
/// so cases can't affect each other, and the user's own tracker (port 5100) is never involved.
/// </summary>
public sealed class App : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _dataDir;
    private readonly HttpClient _http;

    private App(Process process, string dataDir, int port)
    {
        _process = process;
        _dataDir = dataDir;
        // Longer than the chat's own limit for one reply (ChatRunner.MaxReply), so that one decides.
        _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}"), Timeout = TimeSpan.FromMinutes(12) };
    }

    public static async Task<App> StartAsync(string program, string dataDir, string? model)
    {
        Directory.CreateDirectory(dataDir);
        var port = FreePort();
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = dataDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add($"--urls=http://localhost:{port}");
        psi.ArgumentList.Add($"--DataDirectory={dataDir}");
        psi.ArgumentList.Add("--JobSearch:Enabled=false");   // read no job boards or links by itself
        // As a variable rather than an option: with the option the Windows program opens a console window.
        psi.Environment["OpenBrowser"] = "false";
        // Started from inside Claude Code, its settings for that session would reach the chat's AI too.
        if (psi.Environment.ContainsKey("CLAUDECODE"))
            foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("CLAUDE") || k.StartsWith("ANTHROPIC")).ToArray())
                psi.Environment.Remove(name);
        if (model is not null) psi.Environment["ANTHROPIC_MODEL"] = model;

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Couldn't start {program}.");
        process.OutputDataReceived += (_, _) => { };   // the app also writes it to logs/ in its data folder
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var app = new App(process, dataDir, port);
        try
        {
            await app.WaitUntilReadyAsync();
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task WaitUntilReadyAsync()
    {
        for (var start = Stopwatch.StartNew(); start.Elapsed < TimeSpan.FromMinutes(1); await Task.Delay(200))
        {
            if (_process.HasExited) throw new InvalidOperationException($"Job Tracker stopped with exit code {_process.ExitCode}.");
            try
            {
                using var health = await _http.GetAsync("/health");
                if (!health.IsSuccessStatusCode) continue;
            }
            catch (HttpRequestException) { continue; }
            // The last guard against touching someone's real tracker.
            if ((await JobsAsync()).Length > 0) throw new InvalidOperationException("This Job Tracker already has jobs, so it isn't a test copy.");
            return;
        }
        throw new TimeoutException("Job Tracker didn't start within a minute.");
    }

    public async Task SeedAsync(Setup setup, IEnumerable<SavedJob> extra)
    {
        await SendAsync(HttpMethod.Put, "/api/profile", new { profile = setup.Profile });
        foreach (var resume in setup.Resumes) await SendAsync(HttpMethod.Post, "/api/resumes", resume);
        foreach (var job in setup.Jobs.Concat(extra)) await SendAsync(HttpMethod.Post, "/api/jobs", job);
    }

    public async Task<SavedJob[]> JobsAsync() => (await _http.GetFromJsonAsync<SavedJob[]>("/api/jobs", Files.Json))!;

    public async Task<string?> PostingAsync(Guid job)
    {
        using var json = JsonDocument.Parse(await _http.GetStringAsync($"/api/jobs/{job}/posting"));
        return json.RootElement.TryGetProperty("text", out var text) ? text.GetString() : null;
    }

    public async Task<string> ProfileAsync() => await _http.GetStringAsync("/api/profile") + await _http.GetStringAsync("/api/resumes");

    /// <summary>Sends one message the way the chat window does, and reads the streamed reply to its end.</summary>
    public async Task<ChatReply> ChatAsync(string agent, string message)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = JsonContent.Create(new { message, agent }) };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        var text = new StringBuilder();
        string? session = null, error = null;
        while (await reader.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith("data: ")) continue;
            using var json = JsonDocument.Parse(line[6..]);
            string? Get(string name) => json.RootElement.TryGetProperty(name, out var v) ? v.GetString() : null;
            switch (Get("type"))
            {
                case "text": text.Append(Get("value")); break;
                case "done": session = Get("sessionId"); break;
                case "error": error = Get("message"); break;
            }
        }
        return new ChatReply(text.ToString(), session, error);
    }

    /// <summary>Everything the app tells the AI: the chat's own prompt, the connector's instructions and its tools.</summary>
    public async Task<string> PromptsAsync()
    {
        async Task<JsonElement> McpAsync(string method, object parameters)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await _http.SendAsync(request);
            var body = await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
            var data = body.Split('\n').FirstOrDefault(l => l.StartsWith("data: "))?[6..] ?? body;
            return JsonDocument.Parse(data).RootElement.GetProperty("result");
        }
        var hello = await McpAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "evals", version = "1" } });
        var tools = await McpAsync("tools/list", new { });
        var page = Path.Combine(_dataDir, "chat", "page-prompt.md");   // written when the chat runs Claude Code
        return (File.Exists(page) ? await File.ReadAllTextAsync(page) + "\n\n" : "")
            + hello.GetProperty("instructions").GetString() + "\n\n"
            + string.Join('\n', tools.GetProperty("tools").EnumerateArray().Select(t => t.GetRawText()).Order(StringComparer.Ordinal));
    }

    private async Task SendAsync(HttpMethod method, string path, object body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, body.GetType(), options: Files.Json) };
        using var response = await _http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{method} {path} gave {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        _process.Dispose();
    }
}

public sealed record ChatReply(string Text, string? SessionId, string? Error);
