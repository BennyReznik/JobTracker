using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using JobTracker.Api.Hosting;

namespace JobTracker.Api.Tests;

/// <summary>The in-app update with files only: no real download, and no new process.</summary>
public class UpdaterTests
{
    private static readonly string Program = Updater.ProgramName;

    /// <summary>A release folder JobTracker-{platform} with the program, wwwroot and settings, zipped or tarred.</summary>
    private static string Release(TempDir dir, string extension, bool withProgram = true)
    {
        var source = Directory.CreateDirectory(dir.File("source", "JobTracker-test")).FullName;
        if (withProgram) File.WriteAllText(Path.Combine(source, Program), "program");
        Directory.CreateDirectory(Path.Combine(source, "wwwroot"));
        File.WriteAllText(Path.Combine(source, "wwwroot", "index.html"), "<html>");
        File.WriteAllText(Path.Combine(source, "appsettings.json"), "{}");
        var archive = dir.File($"release{extension}");
        if (extension == ".zip") ZipFile.CreateFromDirectory(dir.File("source"), archive);
        else
        {
            using var file = File.Create(archive);
            using var gzip = new GZipStream(file, CompressionLevel.Fastest);
            TarFile.CreateFromDirectory(dir.File("source"), gzip, includeBaseDirectory: false);
        }
        return archive;
    }

    [Theory]
    [InlineData(".zip")]
    [InlineData(".tar.gz")]
    public void A_release_is_unpacked_into_a_new_folder_never_over_one_that_is_there(string extension)
    {
        using var dir = new TempDir();
        var archive = Release(dir, extension);
        var versions = Directory.CreateDirectory(dir.File("versions")).FullName;

        var first = Updater.Unpack(archive, extension, versions, "2.0.0");
        var second = Updater.Unpack(archive, extension, versions, "2.0.0");

        Assert.Equal(Path.Combine(versions, "JobTracker-2.0.0"), first);
        Assert.Equal(Path.Combine(versions, "JobTracker-2.0.0 (2)"), second);
        Assert.True(File.Exists(Path.Combine(first, Program)));
        Assert.True(File.Exists(Path.Combine(first, "wwwroot", "index.html")));
        Assert.Equal(["JobTracker-2.0.0", "JobTracker-2.0.0 (2)"], Directory.GetDirectories(versions).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_download_without_the_program_is_refused_and_leaves_nothing_behind()
    {
        using var dir = new TempDir();
        var archive = Release(dir, ".zip", withProgram: false);
        var versions = Directory.CreateDirectory(dir.File("versions")).FullName;

        var e = Assert.Throws<UpdateException>(() => Updater.Unpack(archive, ".zip", versions, "2.0.1"));
        Assert.Contains("doesn't contain the program", e.Message);
        Assert.Empty(Directory.GetFileSystemEntries(versions));
    }

    [Fact]
    public void A_tar_with_a_file_outside_its_folder_is_refused()
    {
        using var dir = new TempDir();
        var archive = dir.File("evil.tar.gz");
        using (var file = File.Create(archive))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var writer = new TarWriter(gzip))
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "../outside.txt") { DataStream = new MemoryStream([1, 2, 3]) };
            writer.WriteEntry(entry);
        }
        var versions = Directory.CreateDirectory(dir.File("versions")).FullName;

        Assert.Throws<UpdateException>(() => Updater.Unpack(archive, ".tar.gz", versions, "2.0.2"));
        Assert.False(File.Exists(dir.File("outside.txt")));
    }

    [Fact]
    public void The_download_is_used_only_if_its_SHA256_matches_the_release()
    {
        using var dir = new TempDir();
        var file = dir.File("download.zip");
        File.WriteAllText(file, "release");
        var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

        Assert.True(Updater.HashMatches(file, sha));
        Assert.True(Updater.HashMatches(file, sha.ToUpperInvariant()));
        Assert.False(Updater.HashMatches(file, new string('0', 64)));
    }

    [Fact]
    public async Task Downloads_and_says_how_far_it_got()
    {
        using var dir = new TempDir();
        var bytes = new byte[300_000];
        var http = new HttpClient(new Serve(bytes));
        var seen = new List<int>();

        await Updater.DownloadAsync(http, "https://github.com/x/JobTracker-win-x64.zip", dir.File("d"), seen.Add, CancellationToken.None);

        Assert.Equal(bytes.Length, new FileInfo(dir.File("d")).Length);
        Assert.Equal(100, seen[^1]);
    }

    /// <summary>An old version's folder, as a version unpacked from a release leaves it.</summary>
    private static string OldCopy(TempDir dir, string name)
    {
        var old = Directory.CreateDirectory(dir.File(name)).FullName;
        File.WriteAllText(Path.Combine(old, Program), "old program");
        Directory.CreateDirectory(Path.Combine(old, "wwwroot"));
        File.WriteAllText(Path.Combine(old, "appsettings.json"), "{}");
        File.WriteAllText(Path.Combine(old, "e_sqlite3.dll"), "");
        return old;
    }

    [Fact]
    public void The_old_folder_is_removed_only_when_it_holds_just_the_program()
    {
        using var dir = new TempDir();
        var replacement = OldCopy(dir, "JobTracker-2.0.0");
        var data = Directory.CreateDirectory(dir.File("data-folder")).FullName;

        var plain = OldCopy(dir, "plain");
        var message = Updater.RemoveOld(plain, replacement, data);
        Assert.Contains(" was ", message);
        Assert.False(Directory.Exists(plain));

        var withNotes = OldCopy(dir, "with-notes");
        File.WriteAllText(Path.Combine(withNotes, "my notes.txt"), "mine");
        Assert.Contains("my notes.txt", Updater.RemoveOld(withNotes, replacement, data));
        Assert.True(Directory.Exists(withNotes));

        var withPhotos = OldCopy(dir, "with-photos");
        Directory.CreateDirectory(Path.Combine(withPhotos, "photos"));
        Assert.Contains("photos", Updater.CanRemove(withPhotos, replacement, data));
    }

    [Fact]
    public void An_old_folder_whose_program_is_still_in_use_is_left_whole()
    {
        using var dir = new TempDir();
        var replacement = OldCopy(dir, "JobTracker-2.0.0");
        var data = Directory.CreateDirectory(dir.File("data-folder")).FullName;
        var old = OldCopy(dir, "in-use");

        string message;
        using (File.Open(Path.Combine(old, Program), FileMode.Open, FileAccess.Read, FileShare.None))
            message = Updater.RemoveOld(old, replacement, data, wait: TimeSpan.FromSeconds(1));

        Assert.Contains("still in use", message);
        Assert.True(File.Exists(Path.Combine(old, "appsettings.json")));
        Assert.Contains(" was ", Updater.RemoveOld(old, replacement, data));
    }

    [Fact]
    public void An_old_folder_with_the_data_of_versions_up_to_1_6_is_kept_but_an_empty_data_folder_is_not()
    {
        using var dir = new TempDir();
        var replacement = OldCopy(dir, "JobTracker-2.0.0");
        var data = Directory.CreateDirectory(dir.File("data-folder")).FullName;

        var withData = OldCopy(dir, "with-data");
        Directory.CreateDirectory(Path.Combine(withData, "data"));
        File.WriteAllText(Path.Combine(withData, "data", "jobs.db"), "jobs");
        Assert.Contains("saved data", Updater.CanRemove(withData, replacement, data));

        var onlyLogs = OldCopy(dir, "only-logs");
        Directory.CreateDirectory(Path.Combine(onlyLogs, "data", "logs"));
        Assert.Null(Updater.CanRemove(onlyLogs, replacement, data));
    }

    [Fact]
    public void Never_a_folder_that_is_not_the_program_holds_the_new_version_or_the_data_or_is_home()
    {
        using var dir = new TempDir();
        var replacement = OldCopy(dir, "JobTracker-2.0.0");
        var data = Directory.CreateDirectory(dir.File("data-folder")).FullName;

        var notApp = Directory.CreateDirectory(dir.File("not-app")).FullName;
        Assert.NotNull(Updater.CanRemove(notApp, replacement, data));

        var holdsNew = OldCopy(dir, "holds-new");
        var inside = OldCopy(dir, Path.Combine("holds-new", "JobTracker-2.0.0"));
        Assert.Contains("same folder", Updater.CanRemove(holdsNew, inside, data));

        var holdsData = OldCopy(dir, "holds-data");
        Assert.Contains("your data", Updater.CanRemove(holdsData, replacement, Path.Combine(holdsData, "JobTracker")));

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home != "") Assert.NotNull(Updater.CanRemove(home, replacement, data));
    }

    [Fact]
    public void The_hand_over_options_are_taken_out_of_the_others()
    {
        var (handOver, options) = HandOver.Parse(["--StopWhenClosed=false", HandOver.UpdatedFromOption, "/old/JobTracker",
            HandOver.AfterOption, "42", HandOver.RemoveOldOption]);
        Assert.Equal(new HandOver("/old/JobTracker", 42, RemoveOld: true), handOver);
        Assert.Equal(["--StopWhenClosed=false"], options);

        var (none, rest) = HandOver.Parse(["--urls", "http://localhost:5200"]);
        Assert.Equal(new HandOver(), none);
        Assert.Equal(["--urls", "http://localhost:5200"], rest);
    }

    [Fact]
    public async Task Settings_save_a_folder_for_new_versions_and_refuse_one_that_does_not_exist()
    {
        await using var app = new AppFactory();
        var http = app.CreateClient();
        var folder = Directory.CreateDirectory(app.Data.File("versions")).FullName;

        var saved = await http.PutAsJsonAsync("/api/update/settings", new { folder, removeOld = false });
        var settings = JsonNode.Parse(await http.GetStringAsync("/api/update/settings"))!;
        var missing = await http.PutAsJsonAsync("/api/update/settings", new { folder = app.Data.File("missing"), removeOld = true });

        Assert.True(saved.IsSuccessStatusCode);
        Assert.Equal(folder, settings["updateFolder"]!.GetValue<string>());
        Assert.False(settings["removeOld"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("doesn't exist", JsonNode.Parse(await missing.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task No_update_is_going_and_there_is_none_to_install_outside_the_downloaded_program()
    {
        await using var app = new AppFactory();
        var http = app.CreateClient();

        var status = JsonNode.Parse(await http.GetStringAsync("/api/update/status"))!;
        Assert.Equal("idle", status["state"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/api/update/install", null)).StatusCode);
    }

    [Fact]
    public async Task The_app_says_its_version_and_only_the_downloaded_program_can_be_asked_to_stop()
    {
        await using var app = new AppFactory();
        var http = app.CreateClient();

        var info = JsonNode.Parse(await http.GetStringAsync("/api/app"))!;
        Assert.Equal(AppInfo.Version, info["version"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/app/stop", null)).StatusCode);
    }

    /// <summary>Serves the bytes, with their length.</summary>
    private sealed class Serve(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
