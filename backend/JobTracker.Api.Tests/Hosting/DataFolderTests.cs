using JobTracker.Api.Hosting;

namespace JobTracker.Api.Tests;

/// <summary>Updating the downloaded program: the data of an older copy (kept next to its program) is found and copied.</summary>
public class DataFolderTests : IDisposable
{
    private readonly TempDir _downloads = new();

    public void Dispose() => _downloads.Dispose();

    private string OldCopy(string folder, string file, DateTime changed, string program = "JobTracker.exe")
    {
        var app = Directory.CreateDirectory(_downloads.File(folder, "JobTracker-win-x64")).FullName;
        File.WriteAllText(Path.Combine(app, program), "");
        var path = Path.Combine(app, "data", file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, file);
        File.SetLastWriteTimeUtc(path, changed);
        return Path.Combine(app, "data");
    }

    [Fact]
    public void Finds_the_newest_older_copy_and_copies_its_data_without_the_logs()
    {
        var now = DateTime.UtcNow;
        OldCopy("first", "jobs.db", now.AddDays(-3));
        var newest = OldCopy("second", "jobs.db", now);
        File.WriteAllText(Path.Combine(newest, "jobs.db-wal"), "wal");
        Directory.CreateDirectory(Path.Combine(newest, "logs"));
        File.WriteAllText(Path.Combine(newest, "logs", "jobtracker-2026-12-01.log"), "log");
        // A "data" folder that isn't Job Tracker's.
        Directory.CreateDirectory(_downloads.File("notes", "data"));
        File.WriteAllText(_downloads.File("notes", "data", "x.txt"), "not ours");

        var found = DataFolder.FindOld([_downloads.Path], depth: 3);
        Assert.Equal(newest, found);

        var to = _downloads.File("fixed");
        DataFolder.Copy(found!, to);
        Assert.True(File.Exists(Path.Combine(to, "jobs.db")));
        Assert.True(File.Exists(Path.Combine(to, "jobs.db-wal")));   // recent changes come along
        Assert.False(Directory.Exists(Path.Combine(to, "logs")));
        Assert.True(File.Exists(Path.Combine(newest, "jobs.db")));   // the old copy is left as it was
    }

    [Fact]
    public void Finds_the_Mac_and_Linux_program_too()
    {
        var data = OldCopy("mac", "jobs.db", DateTime.UtcNow, program: "JobTracker");
        Assert.Equal(data, DataFolder.FindOld([_downloads.Path], depth: 3));
    }

    [Fact]
    public void Only_logs_is_not_saved_data_and_nothing_is_found_where_there_is_no_copy()
    {
        var onlyLogs = Directory.CreateDirectory(_downloads.File("only-logs", "logs")).Parent!.FullName;
        Assert.False(DataFolder.HasData(onlyLogs));
        Directory.CreateDirectory(_downloads.File("notes", "data"));
        File.WriteAllText(_downloads.File("notes", "data", "x.txt"), "not ours");
        Assert.Null(DataFolder.FindOld([_downloads.Path], depth: 3));
    }

    [Fact]
    public void Copying_keeps_a_file_that_is_already_there()
    {
        var old = OldCopy("old", "profile.json", DateTime.UtcNow);
        var to = Directory.CreateDirectory(_downloads.File("fixed")).FullName;
        File.WriteAllText(Path.Combine(to, "profile.json"), "newer");
        DataFolder.Copy(old, to);
        Assert.Equal("newer", File.ReadAllText(Path.Combine(to, "profile.json")));
    }
}
