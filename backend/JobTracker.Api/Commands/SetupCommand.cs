using JobTracker.Api.Connector;
using JobTracker.Api.Hosting;

namespace JobTracker.Api.Commands;

/// <summary>"JobTracker setup &lt;app&gt;": add the connector to an AI app's settings (see Connector/AiToolSetup.cs).</summary>
public static class SetupCommand
{
    public static int Run(string[] args)
    {
        var defaultUrl = AppEnvironment.DefaultUrl;
        var exe = Environment.ProcessPath ?? "JobTracker";
        var urlArg = args.FirstOrDefault(a => a.StartsWith("--url=", StringComparison.Ordinal))?["--url=".Length..];
        var tools = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (tools.Length == 0)
        {
            Console.WriteLine("Connect Job Tracker to the AI app you already use. Run:");
            Console.WriteLine();
            Console.WriteLine("  JobTracker setup <app>      (one or more of the names below)");
            Console.WriteLine();
            foreach (var t in AiToolSetup.Tools)
                Console.WriteLine($"  {t.Id,-16}{t.Name}");
            Console.WriteLine();
            Console.WriteLine("Settings files are backed up before they're changed, and only the job-tracker entry is added.");
            Console.WriteLine($"If Job Tracker runs on another port, add --url=http://localhost:5200/mcp (default {defaultUrl}/mcp).");
            return 0;
        }

        var ok = true;
        foreach (var tool in tools)
        {
            var name = AiToolSetup.Tools.FirstOrDefault(t => t.Id == tool)?.Name ?? tool;
            var result = AiToolSetup.Run(tool, urlArg ?? $"{defaultUrl}/mcp", exe);
            Console.WriteLine($"{name}: {(result.Ok ? "done" : "not done")}");
            foreach (var line in result.Message.Split('\n'))
                Console.WriteLine($"  {line}");
            Console.WriteLine();
            ok &= result.Ok;
        }
        return ok ? 0 : 1;
    }
}
