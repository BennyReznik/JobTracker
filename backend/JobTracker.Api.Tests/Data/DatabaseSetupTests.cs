using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Tests;

public class DatabaseSetupTests : IDisposable
{
    private readonly TempDir _dir = new();

    private AppDbContext Open() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _dir.File("jobs.db"), Pooling = false }.ToString())
            .Options);

    public void Dispose() => _dir.Dispose();

    /// <summary>Job search and the postings (1.9): dropped in the order that keeps the foreign key happy.</summary>
    private static readonly string[] TablesAddedAfter1_3 = ["FoundJobs", "WatchedCompanies", "SearchSettings", "JobPostings"];

    [Fact]
    public async Task Creates_a_new_database_with_the_default_settings()
    {
        await using var db = Open();
        await DatabaseSetup.MigrateAsync(db);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Contains(DatabaseSetup.Baseline, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal("08:00", (await db.Settings.SingleAsync()).LeaveFrom);
        Assert.Empty(await db.Jobs.ToListAsync());
    }

    [Fact]
    public async Task Keeps_the_data_in_a_database_made_by_version_1_3_or_earlier()
    {
        // Versions up to 1.3 created the tables directly, without migration history.
        await using (var old = Open())
        {
            await old.Database.EnsureCreatedAsync();
            // Without the tables later versions added (their migrations create them).
            foreach (var table in TablesAddedAfter1_3)
                await old.Database.ExecuteSqlRawAsync($"DROP TABLE \"{table}\"");
            old.Jobs.Add(new Job { Company = "Contoso", Role = "Backend Engineer", Status = JobStatus.Skipped });
            (await old.Settings.SingleAsync()).LeaveFrom = "07:30";
            await old.SaveChangesAsync();
            // Nor the columns they added.
            await old.Database.ExecuteSqlRawAsync("ALTER TABLE \"Jobs\" DROP COLUMN \"Resume\"");
            await old.Database.ExecuteSqlRawAsync("ALTER TABLE \"Jobs\" DROP COLUMN \"RemindFrom\"");
            await old.Database.ExecuteSqlRawAsync("ALTER TABLE \"Settings\" DROP COLUMN \"RemindAfterDays\"");
        }

        await using var db = Open();
        await DatabaseSetup.MigrateAsync(db);

        Assert.Equal([DatabaseSetup.Baseline], (await db.Database.GetAppliedMigrationsAsync()).Take(1));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var job = await db.Jobs.SingleAsync();
        Assert.Equal("Contoso", job.Company);
        Assert.Equal(JobStatus.Skipped, job.Status);
        var settings = await db.Settings.SingleAsync();
        Assert.Equal(("07:30", 14), (settings.LeaveFrom, settings.RemindAfterDays));
    }

    [Fact]
    public async Task Starting_again_changes_nothing()
    {
        await using (var first = Open())
        {
            await DatabaseSetup.MigrateAsync(first);
            first.Jobs.Add(new Job { Company = "Fabrikam" });
            await first.SaveChangesAsync();
        }

        await using var db = Open();
        await DatabaseSetup.MigrateAsync(db);
        Assert.Equal("Fabrikam", (await db.Jobs.SingleAsync()).Company);
    }

    [Fact]
    public void Every_model_change_has_a_migration()
    {
        // Fails when a field was added or changed without `dotnet ef migrations add <Name> -o Data/Migrations`.
        using var db = Open();
        Assert.False(db.Database.HasPendingModelChanges(), "The model changed: add a migration (see Data/DatabaseSetup.cs).");
    }
}
