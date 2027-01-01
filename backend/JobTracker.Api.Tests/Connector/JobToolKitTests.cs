using System.Text.Json;
using JobTracker.Api.Connector;
using JobTracker.Api.Models;

namespace JobTracker.Api.Tests;

/// <summary>How the AI connector turns add_job / update_job arguments into a job.</summary>
public class JobToolKitTests
{
    private static Dictionary<string, JsonElement> Args(object values) =>
        JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static Job Existing() => new()
    {
        Company = "Acme",
        Role = "Engineer",
        Status = JobStatus.Applied,
        Applied = new DateOnly(2026, 11, 1),
        Location = "Springfield",
        CarMin = 15,
        Notes = "First line.",
    };

    [Fact]
    public void A_new_job_is_a_wishlist_job_by_default()
    {
        var input = JobToolKit.Merge(null, Args(new { company = "Acme", role = "Engineer" }), out _);
        Assert.Equal(JobStatus.Wishlist, input.Status);
        Assert.Equal("Acme", input.Company);
    }

    [Fact]
    public void Fields_that_are_not_given_are_kept()
    {
        var input = JobToolKit.Merge(Existing(), Args(new { nextStep = "Phone screen" }), out var changed);

        Assert.Equal("Acme", input.Company);
        Assert.Equal(JobStatus.Applied, input.Status);
        Assert.Equal(new DateOnly(2026, 11, 1), input.Applied);
        Assert.Equal(15, input.CarMin);
        Assert.Equal("Phone screen", input.NextStep);
        Assert.Equal(["nextStep"], changed);
    }

    [Fact]
    public void An_empty_string_clears_a_field()
    {
        var input = JobToolKit.Merge(Existing(), Args(new { location = "" }), out var changed);
        Assert.Null(input.Location);
        Assert.Equal(["location"], changed);
    }

    [Fact]
    public void NotesAppend_adds_a_line()
    {
        var input = JobToolKit.Merge(Existing(), Args(new { notesAppend = "Outcome: rejected on 2026-12-01." }), out var changed);
        Assert.Equal("First line.\nOutcome: rejected on 2026-12-01.", input.Notes);
        Assert.Equal(["notes"], changed);
    }

    [Fact]
    public void NotesAppend_on_empty_notes_starts_them()
    {
        var job = Existing();
        job.Notes = null;
        var input = JobToolKit.Merge(job, Args(new { notesAppend = "Applied." }), out _);
        Assert.Equal("Applied.", input.Notes);
    }

    [Theory]
    [InlineData("skipped", JobStatus.Skipped)]
    [InlineData("Interviewing", JobStatus.Interviewing)]
    [InlineData(" REJECTED ", JobStatus.Rejected)]
    [InlineData("noResponse", JobStatus.NoResponse)]
    public void Status_is_read_in_any_case(string given, JobStatus expected)
    {
        var input = JobToolKit.Merge(Existing(), Args(new { status = given }), out _);
        Assert.Equal(expected, input.Status);
    }

    [Fact]
    public void An_unknown_status_is_refused()
    {
        var ex = Assert.Throws<FormatException>(() => JobToolKit.Merge(null, Args(new { company = "Acme", status = "ghosted" }), out _));
        Assert.Contains("skipped", ex.Message);
    }

    [Theory]
    [InlineData("01/12/2026")]
    [InlineData("2026-13-01")]
    [InlineData("yesterday")]
    public void Dates_must_be_yyyy_MM_dd(string date)
    {
        var ex = Assert.Throws<FormatException>(() => JobToolKit.Merge(null, Args(new { company = "Acme", applied = date }), out _));
        Assert.Contains("applied", ex.Message);
    }

    [Fact]
    public void Numbers_can_come_as_text()
    {
        var input = JobToolKit.Merge(null, Args(new { company = "Acme", carMin = "25", transitMax = 70 }), out _);
        Assert.Equal(25, input.CarMin);
        Assert.Equal(70, input.TransitMax);
    }

    [Fact]
    public void Setting_the_same_value_is_not_a_change()
    {
        JobToolKit.Merge(Existing(), Args(new { company = "Acme", status = "applied", carMin = 15 }), out var changed);
        Assert.Empty(changed);
    }

    [Fact]
    public void Text_is_trimmed()
    {
        var input = JobToolKit.Merge(null, Args(new { company = "  Acme ", role = "\tEngineer\n" }), out _);
        Assert.Equal("Acme", input.Company);
        Assert.Equal("Engineer", input.Role);
    }
}
