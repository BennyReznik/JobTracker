using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace JobTracker.Api.Data;

/// <summary>
/// Creates the database on first start and upgrades it when a new version changes it.
///
/// To change the database (for example a new Job field): change the model, then from backend/JobTracker.Api run
///   dotnet ef migrations add &lt;Name&gt; -o Data/Migrations
/// Every user's database is upgraded the next time the app (or the AI connector) starts; their data is kept.
/// </summary>
public static class DatabaseSetup
{
    /// <summary>SQLite: the whole database is one file, jobs.db in the data folder.</summary>
    public static IServiceCollection AddJobTrackerDatabase(this IServiceCollection services, string dataDir)
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dataDir, "jobs.db") }.ToString();
        return services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
    }

    /// <summary>The migration matching the tables that versions 1.0 to 1.3 created without migrations.</summary>
    internal const string Baseline = "20261206154056_Initial";

    public static async Task MigrateAsync(AppDbContext db, CancellationToken ct = default)
    {
        await AdoptDatabaseWithoutHistoryAsync(db, ct);
        await db.Database.MigrateAsync(ct);
    }

    /// <summary>
    /// Versions up to 1.3 created the tables directly, so their databases have no migration history.
    /// Their tables are exactly the baseline migration, so record it as applied instead of running it.
    /// </summary>
    private static async Task AdoptDatabaseWithoutHistoryAsync(AppDbContext db, CancellationToken ct)
    {
        var history = db.GetService<IHistoryRepository>();
        if (await history.ExistsAsync(ct) || !await TableExistsAsync(db, "Jobs", ct)) return;

        await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript(), ct);
        await db.Database.ExecuteSqlRawAsync(
            history.GetInsertScript(new HistoryRow(Baseline, ProductInfo.GetVersion())), ct);
    }

    private static async Task<bool> TableExistsAsync(AppDbContext db, string table, CancellationToken ct) =>
        await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = {table}")
            .SingleAsync(ct) > 0;
}
