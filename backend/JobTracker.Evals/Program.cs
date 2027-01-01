using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JobTracker.Evals;

// Measures how often the chat's AI gets job details right. Usually started by run-evals.ps1:
//   JobTracker.Evals run --app <JobTracker program> --results <folder> [--name baseline] [--case id,id] [--tries 3]
//                        [--parallel 2] [--agent claude|copilot] [--model <name>]
//   JobTracker.Evals compare <before.json> <after.json>
// It uses the plan of the AI tool that is signed in on this computer.

Console.OutputEncoding = Encoding.UTF8;
if (args is ["compare", var beforeFile, var afterFile])
{
    Console.WriteLine(Report.Compare(Files.Read<RunResult>(beforeFile), Files.Read<RunResult>(afterFile)));
    return 0;
}

string? Option(string name) => Array.IndexOf(args, $"--{name}") is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
if (args is not ["run", ..] || Option("app") is not { } program || Option("results") is not { } resultsDir)
{
    Console.Error.WriteLine("Use run-evals.ps1, or: run --app <JobTracker program> --results <folder>");
    return 2;
}

var folder = Path.Combine(AppContext.BaseDirectory, "Cases");
var setup = Setup.Load(folder);
var cases = EvalCase.LoadAll(folder);
if (Option("case") is { } only)
{
    var ids = only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    if (ids.Except(cases.Select(c => c.Id)).ToArray() is { Length: > 0 } unknown)
    {
        Console.Error.WriteLine($"No case called {string.Join(", ", unknown)}. The cases: {string.Join(", ", cases.Select(c => c.Id))}");
        return 2;
    }
    cases = [.. cases.Where(c => ids.Contains(c.Id))];
}
var tries = int.Parse(Option("tries") ?? "1");
var agent = Option("agent") ?? "claude";
var started = DateTime.Now;
var temp = Directory.CreateTempSubdirectory("job-tracker-evals-").FullName;
string? prompts = null, model = null;
Console.WriteLine($"{cases.Length * tries} chat messages to {agent}, each a few AI calls, on your own plan.");

var results = new List<CaseResult>();
using var stop = new CancellationTokenSource();
try
{
    await Parallel.ForEachAsync(
        Enumerable.Range(1, tries).SelectMany(t => cases.Select(c => (Case: c, Try: t))),
        new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Option("parallel") ?? "2"), CancellationToken = stop.Token },
        async (work, _) =>
        {
            var result = await RunAsync(work.Case, work.Try);
            lock (results)
            {
                results.Add(result);
                Console.WriteLine($"{(result.Error is not null ? "ERROR" : result.Passed ? "ok   " : "WRONG")} {result.Id} ({result.Checks.Count(c => c.Passed)}/{result.Checks.Count}, {result.Seconds:F0} s){(result.Error is { } e ? $": {e}" : "")}");
                // The AI stopped answering, most likely because the plan's limit is reached: the rest would fail too.
                if (results.Count >= 3 && results[^3..].All(r => r.Error is not null)) stop.Cancel();
            }
        });
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Stopped: three cases in a row got no answer. Run the cases that are left with -Case.");
}
finally
{
    try { Directory.Delete(temp, recursive: true); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Couldn't delete {temp}: {e.Message}"); }
}

var order = cases.Select(c => c.Id).ToList();
var run = new RunResult(Option("name") ?? started.ToString("yyyy-MM-dd HH:mm"), started, agent, model ?? Option("model") ?? "unknown",
    prompts is null ? "unknown" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prompts)))[..8], tries,
    [.. results.OrderBy(r => order.IndexOf(r.Id)).ThenBy(r => r.Try)]);
var report = Report.Text(run);
Directory.CreateDirectory(resultsDir);
var file = Path.Combine(resultsDir, $"{started:yyyyMMdd-HHmmss}-{string.Concat(run.Name.Select(c => char.IsLetterOrDigit(c) ? c : '-'))}");
await File.WriteAllTextAsync(file + ".json", JsonSerializer.Serialize(run, Files.Json));
await File.WriteAllTextAsync(file + ".md", report);
if (prompts is not null) await File.WriteAllTextAsync(Path.Combine(resultsDir, $"prompt-{run.PromptVersion}.txt"), prompts);
Console.WriteLine();
Console.WriteLine(report);
Console.WriteLine($"Saved in {file}.md and .json");
return 0;

async Task<CaseResult> RunAsync(EvalCase test, int attempt)
{
    var clock = Stopwatch.StartNew();
    try
    {
        await using var app = await App.StartAsync(program, Path.Combine(temp, $"{test.Id}-{attempt}"), Option("model"));
        await app.SeedAsync(setup, test.TrackedJobs);
        var before = await app.JobsAsync();
        var profile = await app.ProfileAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);

        var reply = await app.ChatAsync(agent, test.ChatMessage);

        var after = await app.JobsAsync();
        var added = after.Where(a => before.All(b => b.Id != a.Id)).ToArray();
        var posting = added is [{ Id: { } id }, ..] ? await app.PostingAsync(id) : null;
        var transcript = agent == "claude" ? Transcript.Take(reply.SessionId) : null;
        prompts ??= await app.PromptsAsync();
        model ??= transcript?.Model;
        var checks = Scoring.Score(test, new Outcome(before, after, posting, transcript?.WebRequests, await app.ProfileAsync() != profile, today));
        return new(test.Id, test.Why, attempt, checks, reply.Error, clock.Elapsed.TotalSeconds, transcript?.AiCalls, transcript?.OutputTokens,
            reply.Text, added, transcript?.Tools);
    }
    catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TimeoutException or TaskCanceledException or IOException)
    {
        return new(test.Id, test.Why, attempt, [], e.Message, clock.Elapsed.TotalSeconds, null, null, "", [], null);
    }
}
