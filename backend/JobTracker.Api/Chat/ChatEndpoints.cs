using System.Text.Json;
using JobTracker.Api.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace JobTracker.Api.Chat;

/// <summary>The chat window: the user's own AI tool answers inside the page (see ChatRunner.cs).</summary>
public static class ChatEndpoints
{
    public static void MapChatEndpoints(this RouteGroupBuilder api)
    {
        // Which AI tools are installed on this computer, for the chat's agent picker.
        api.MapGet("/chat/status", (ChatRunner chat, AppEnvironment env) => new ChatStatusDto(
            chat.Agents.Select(a => new ChatAgentDto(a.Id, a.Name, a.FindProgram() is not null, a.SetupSteps)).ToArray(),
            env.InContainer));

        api.MapPost("/chat", async (ChatRequestDto input, HttpContext ctx, ChatRunner chat, IServer server) =>
        {
            if (string.IsNullOrWhiteSpace(input.Message) || chat.Agent(input.Agent ?? "claude") is not { } agent)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            // The reply streams back as server-sent events: text pieces, tools in use, then done or error.
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            async Task Emit(ChatEvent ev)
            {
                await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize<object>(ev, Json)}\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
            await chat.RunAsync(agent, input.Message.Trim(), input.SessionId, ConnectorUrl(server), Emit, ctx.RequestAborted);
        });
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The connector's address as seen from this computer, for the AI tool the chat runs. In Docker that's the
    /// container's own port (8080), not the one the browser uses.
    /// </summary>
    private static string ConnectorUrl(IServer server)
    {
        var address = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault() ?? AppEnvironment.DefaultUrl;
        address = address.Replace("://+", "://localhost").Replace("://*", "://localhost");
        var uri = new UriBuilder(address);
        if (uri.Host is "[::]" or "::" or "0.0.0.0") uri.Host = "localhost";
        uri.Path = "/mcp";
        return uri.Uri.ToString();
    }
}

public record ChatAgentDto(string Id, string Name, bool Installed, string[] SetupSteps);
public record ChatStatusDto(ChatAgentDto[] Agents, bool InContainer);
public record ChatRequestDto(string? Message, string? SessionId, string? Agent);
