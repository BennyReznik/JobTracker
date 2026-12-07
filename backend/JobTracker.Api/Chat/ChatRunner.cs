using System.Diagnostics;
using System.Text;

namespace JobTracker.Api.Chat;

/// <summary>
/// The chat window inside Job Tracker. Each message runs the AI command-line tool the user picked
/// (Claude Code or GitHub Copilot) in the background, connected to this app's /mcp connector and to the web,
/// so it uses the plan they already pay for and no API key is stored here. The reply is streamed back to the page.
/// </summary>
public sealed class ChatRunner(string dataDir, IConfiguration config, ILogger<ChatRunner> log)
{
    /// <summary>The longest one reply may take (reading a few pages and saving a job takes a minute or two).</summary>
    private static readonly TimeSpan MaxReply = TimeSpan.FromMinutes(10);

    public IReadOnlyList<IChatAgent> Agents { get; } = ChatAgents.All(config);

    public IChatAgent? Agent(string? id) =>
        Agents.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    public async Task RunAsync(IChatAgent agent, string message, string? sessionId, string connectorUrl,
        Func<ChatEvent, Task> emit, CancellationToken ct)
    {
        if (agent.FindProgram() is not { } program)
        {
            await emit(new ChatEvent.Error(
                $"{agent.Name} isn't installed on this computer. {string.Join(" ", agent.SetupSteps)} Then send your message again.",
                "not-installed"));
            return;
        }

        // A new conversation gets a new id; the page sends it back to continue.
        var continuing = Guid.TryParse(sessionId, out var existing);
        var session = continuing ? existing.ToString() : Guid.NewGuid().ToString();

        // An empty folder of its own, so the AI has no project files around it.
        var workDir = Path.Combine(dataDir, "chat");
        Directory.CreateDirectory(workDir);

        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in agent.Arguments(workDir, connectorUrl, session, continuing)) psi.ArgumentList.Add(arg);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MaxReply);
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not start {Agent} at {Program}", agent.Name, program);
            await emit(new ChatEvent.Error($"Couldn't start {agent.Name}: {ex.Message}"));
            return;
        }

        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        var reader = agent.NewReader(session);
        try
        {
            // The message goes in on stdin, so its length and characters never meet a command line.
            await process.StandardInput.WriteAsync(agent.Prompt(message, continuing).AsMemory(), timeout.Token);
            process.StandardInput.Close();

            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                foreach (var ev in reader.Read(line))
                    await emit(ev);

            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            if (!ct.IsCancellationRequested)   // the page is still there: tell it why
                await emit(new ChatEvent.Error("The AI took too long to answer, so it was stopped. Try again."));
            return;
        }
        catch (IOException)
        {
            Stop(process);   // the page closed the connection
            return;
        }

        if (!reader.Finished)
        {
            var errorText = (await stderr).Trim();
            log.LogWarning("{Agent} ended without a reply (exit code {ExitCode}): {Error}", agent.Name, process.ExitCode, Tail(errorText));
            await emit(ChatText.IsNotSignedIn(errorText)
                ? ChatText.NotSignedIn(agent)
                : process.ExitCode == 0
                    ? new ChatEvent.Done(session)
                    : new ChatEvent.Error($"{agent.Name} stopped without answering{(errorText.Length > 0 ? $": {Tail(errorText)}" : ".")}"));
        }
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already gone */ }
    }

    private static string Tail(string text) => text.Length <= 300 ? text : "…" + text[^300..];
}
