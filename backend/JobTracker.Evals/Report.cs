using System.Text;
using System.Text.Json.Serialization;

namespace JobTracker.Evals;

public sealed record CaseResult(string Id, string Why, int Try, List<Check> Checks, string? Error, double Seconds, int? AiCalls,
    int? OutputTokens, string Reply, SavedJob[] NewJobs, ToolCall[]? Tools)
{
    public bool Passed => Error is null && Checks.All(c => c.Passed);
}

/// <summary>One run: enough to compare it with another one.</summary>
/// <param name="PromptVersion">Changes whenever the text the app gives the AI changes (instructions, tools, chat prompt).</param>
public sealed record RunResult(string Name, DateTime Started, string Agent, string Model, string PromptVersion, int Tries,
    List<CaseResult> Results)
{
    /// <summary>The cases the AI answered. An error (no plan left, no internet) says nothing about how good the answers are,
    /// and must not count: a job that was never looked at wasn't "added twice" either.</summary>
    [JsonIgnore] public List<CaseResult> Answered => [.. Results.Where(r => r.Error is null)];
    [JsonIgnore] public int Points => Answered.Sum(r => r.Checks.Count(c => c.Passed));
    [JsonIgnore] public int MostPoints => Answered.Sum(r => r.Checks.Count);
    [JsonIgnore] public int AllRight => Answered.Count(r => r.Passed);
}

public static class Report
{
    public static string Text(RunResult run)
    {
        var s = new StringBuilder();
        s.AppendLine($"# {run.Name}").AppendLine()
         .AppendLine($"- AI: {run.Agent}, model {run.Model}")
         .AppendLine($"- Prompt version: {run.PromptVersion}")
         .AppendLine($"- Details right: {Share(run.Points, run.MostPoints)}")
         .AppendLine($"- Cases with everything right: {Share(run.AllRight, run.Answered.Count)}")
         .AppendLine($"- Cases without an answer, not counted: {run.Results.Count - run.Answered.Count}")
         .AppendLine($"- AI calls: {run.Results.Sum(r => r.AiCalls ?? 0)}, output tokens: {run.Results.Sum(r => r.OutputTokens ?? 0):N0}, "
             + $"average {run.Results.Select(r => r.Seconds).DefaultIfEmpty().Average():F0} s a case").AppendLine()
         .AppendLine("| Field | Right |").AppendLine("|---|---|");
        foreach (var (field, right, all) in Fields(run)) s.AppendLine($"| {field} | {Share(right, all)} |");
        s.AppendLine().AppendLine("| Case | Right | |").AppendLine("|---|---|---|");
        foreach (var c in run.Answered.GroupBy(r => r.Id))
            s.AppendLine($"| {c.Key} | {c.Sum(r => r.Checks.Count(x => x.Passed))}/{c.Sum(r => r.Checks.Count)} | {c.First().Why} |");

        s.AppendLine().AppendLine("## What went wrong").AppendLine();
        if (run.Results.All(r => r.Passed)) s.AppendLine("Nothing.");
        foreach (var r in run.Results.Where(r => !r.Passed))
        {
            s.AppendLine($"**{r.Id}**{(run.Tries > 1 ? $" (try {r.Try})" : "")}");
            if (r.Error is not null) s.AppendLine($"- no answer: {r.Error}");
            else foreach (var c in r.Checks.Where(c => !c.Passed)) s.AppendLine($"- {c.Field}: expected {c.Expected}, got {c.Actual}");
            s.AppendLine();
        }
        return s.ToString();
    }

    /// <summary>Two runs side by side. Only the cases that were answered in both count.</summary>
    public static string Compare(RunResult before, RunResult after)
    {
        var both = before.Answered.Select(r => r.Id).Intersect(after.Answered.Select(r => r.Id)).ToHashSet();
        RunResult Only(RunResult r) => r with { Results = [.. r.Results.Where(x => both.Contains(x.Id))] };
        (before, after) = (Only(before), Only(after));
        var s = new StringBuilder();
        s.AppendLine($"| {both.Count} cases | {before.Name} | {after.Name} |").AppendLine("|---|---|---|")
         .AppendLine($"| Model | {before.Model} | {after.Model} |")
         .AppendLine($"| Prompt version | {before.PromptVersion} | {after.PromptVersion} |")
         .AppendLine($"| Tries per case | {before.Tries} | {after.Tries} |")
         .AppendLine($"| **Details right** | {Share(before.Points, before.MostPoints)} | {Share(after.Points, after.MostPoints)} |")
         .AppendLine($"| **Cases with everything right** | {Share(before.AllRight, before.Answered.Count)} | {Share(after.AllRight, after.Answered.Count)} |");
        var then = Fields(before).ToDictionary(f => f.Field);
        foreach (var (field, right, all) in Fields(after))
            s.AppendLine($"| {field} | {(then.TryGetValue(field, out var b) ? Share(b.Right, b.All) : "")} | {Share(right, all)} |");
        return s.ToString();
    }

    private static IEnumerable<(string Field, int Right, int All)> Fields(RunResult run) =>
        run.Answered.SelectMany(r => r.Checks).GroupBy(c => c.Field).Select(g => (g.Key, g.Count(c => c.Passed), g.Count()));

    private static string Share(int part, int all) => all == 0 ? "-" : $"{part}/{all} ({100.0 * part / all:F0}%)";
}
