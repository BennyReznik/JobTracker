using System.Runtime.InteropServices;

namespace JobTracker.Api.Hosting;

public record FolderRequest(string? Start);

/// <summary>A newer version, the in-app update (see Updater.cs) and its settings, for the page.</summary>
public static class UpdateEndpoints
{
    public static void MapUpdateEndpoints(this RouteGroupBuilder api)
    {
        // A newer release on GitHub, for the downloaded program: 200 with its version, page and download, or 204.
        // CanInstall: "Update now" can download, check and start it; otherwise the page links to the download.
        api.MapGet("/update", async (Updates updates) => await updates.CheckAsync() is { } newer
            ? Results.Ok(new
            {
                newer.Version, newer.Url, newer.Download, Current = AppInfo.Version,
                CanInstall = newer is { Download: not null, Sha256: not null },
            })
            : Results.NoContent());

        // The in-app update: starts it in the background, and how it's going.
        api.MapPost("/update/install", async (Updates updates, Updater updater) =>
        {
            if (await updates.CheckAsync() is not { Download: not null, Sha256: not null } newer)
                return Results.BadRequest(new { error = "There's no update that Job Tracker can install. Download it from the release page." });
            return updater.Start(newer) ? Results.Ok() : Results.Conflict(new { error = "An update is already going." });
        });
        api.MapGet("/update/status", (Updater updater) => updater.Status);

        // Where new versions go, and whether the old one is removed.
        api.MapGet("/update/settings", (Updater updater, AppEnvironment env) =>
        {
            var s = updater.Settings();
            return Results.Ok(new
            {
                s.Folder, s.RemoveOld, Updater.DefaultFolder, UpdateFolder = Updater.FolderFor(s), Updater.RemoveLabel,
                CanPick = FolderPicker.Available, AppInfo.Version, Updater.AppFolder, env.DataDirectory,
            });
        });
        api.MapPut("/update/settings", (UpdateSettings s, Updater updater, ILoggerFactory logs) =>
        {
            if (updater.Save(s) is { } error) return Results.BadRequest(new { error });
            logs.CreateLogger(FileLoggerProvider.AppCategory).LogInformation(
                "Update settings saved: new versions go in {Folder}, remove the old one: {RemoveOld}", Updater.FolderFor(updater.Settings()), s.RemoveOld);
            return Results.Ok();
        });

        // The system's folder window, opened by the program as the page can't; 204 when it was closed without choosing.
        api.MapPost("/update/pick-folder", async (FolderRequest r, Updater updater, ILoggerFactory logs) =>
        {
            if (!FolderPicker.Available) return Results.NotFound();
            var start = r.Start is { Length: > 0 } s && Path.IsPathFullyQualified(s) && Directory.Exists(s) ? s : Updater.FolderFor(updater.Settings());
            try
            {
                return await FolderPicker.PickAsync(start, "Where should new versions of Job Tracker go?") is { } folder
                    ? Results.Ok(new { folder }) : Results.NoContent();
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
                logs.CreateLogger(FileLoggerProvider.AppCategory).LogWarning(e, "The folder window didn't open");
                return Results.BadRequest(new { error = "The folder window didn't open. Type the folder's path instead." });
            }
        });
    }
}
