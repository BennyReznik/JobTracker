using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobPosting> JobPostings => Set<JobPosting>();
    public DbSet<AppSettings> Settings => Set<AppSettings>();
    public DbSet<WatchedCompany> WatchedCompanies => Set<WatchedCompany>();
    public DbSet<FoundJob> FoundJobs => Set<FoundJob>();
    public DbSet<SearchSettings> SearchSettings => Set<SearchSettings>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Job>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Company).HasMaxLength(200);
            e.Property(x => x.Role).HasMaxLength(300);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Url).HasMaxLength(2000);
            e.Property(x => x.Resume).HasMaxLength(60);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.UpdatedUtc);
        });

        b.Entity<JobPosting>(e =>
        {
            e.HasKey(x => x.JobId);
            e.Property(x => x.Url).HasMaxLength(2000);
            e.HasOne<Job>().WithOne().HasForeignKey<JobPosting>(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AppSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new AppSettings());
        });

        // Job search (see Search/): the companies watched, the jobs found on their boards, and what to look for.
        b.Entity<WatchedCompany>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Board).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Slug).HasMaxLength(200);
            e.Property(x => x.CareersUrl).HasMaxLength(2000);
            e.HasIndex(x => new { x.Board, x.Slug }).IsUnique();
        });

        b.Entity<FoundJob>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.ExternalId).HasMaxLength(200);
            e.Property(x => x.Company).HasMaxLength(200);
            e.Property(x => x.Role).HasMaxLength(300);
            e.Property(x => x.Url).HasMaxLength(2000);
            e.Property(x => x.Snippet).HasMaxLength(1000);
            e.Property(x => x.Workplace).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.WatchedCompanyId, x.ExternalId }).IsUnique();
            e.HasIndex(x => x.State);
            // Removing a watched company removes the jobs found on its board; tracked jobs that some of them
            // became (added or skipped) stay in the list.
            e.HasOne<WatchedCompany>().WithMany().HasForeignKey(x => x.WatchedCompanyId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SearchSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new SearchSettings());
        });
    }
}
