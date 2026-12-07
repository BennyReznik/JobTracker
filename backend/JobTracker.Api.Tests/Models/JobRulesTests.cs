using JobTracker.Api.Models;

namespace JobTracker.Api.Tests;

public class JobRulesTests
{
    private static JobInput Input(string? company = "Acme", string? role = "Engineer", JobStatus status = JobStatus.Applied) =>
        new(company, role, status, null, null, null, null, null, null, null, null, null, null, null, null);

    [Fact]
    public void Company_or_role_is_enough()
    {
        Assert.Null(JobRules.Validate(Input(company: "Acme", role: null)));
        Assert.Null(JobRules.Validate(Input(company: null, role: "Engineer")));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "  ")]
    public void Needs_a_company_or_a_role(string? company, string? role)
    {
        var errors = JobRules.Validate(Input(company, role));
        Assert.NotNull(errors);
        Assert.Contains("company", errors.Keys);
    }

    [Fact]
    public void Apply_trims_text_and_turns_blanks_into_null()
    {
        var job = new Job { UpdatedUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        var input = Input("  Acme  ", " Engineer ") with
        {
            NextStep = "  ",
            Url = " https://example.com/job ",
            Location = "",
            CarNote = " via Route 2 ",
            Notes = "  kept as written  ",
            CarMin = 10,
            CarMax = 20,
        };

        JobRules.Apply(job, input);

        Assert.Equal("Acme", job.Company);
        Assert.Equal("Engineer", job.Role);
        Assert.Null(job.NextStep);
        Assert.Equal("https://example.com/job", job.Url);
        Assert.Null(job.Location);
        Assert.Equal("via Route 2", job.CarNote);
        Assert.Equal("  kept as written  ", job.Notes);
        Assert.Equal(10, job.CarMin);
        Assert.Equal(20, job.CarMax);
        Assert.True(job.UpdatedUtc > DateTime.UtcNow.AddMinutes(-1));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(30, 50, null)]
    [InlineData(40, 40, null)]
    [InlineData(null, 1440, null)]
    [InlineData(0, null, null)]
    [InlineData(-5, 20, "carMin")]
    [InlineData(10, 1441, "carMax")]
    [InlineData(45, 20, "carMax")]  // max below min
    public void Commute_minutes_must_make_sense(int? min, int? max, string? badField)
    {
        var errors = JobRules.Validate(Input("Acme", "Engineer") with { CarMin = min, CarMax = max });
        if (badField is null) Assert.Null(errors);
        else Assert.Equal([badField], errors!.Keys);
    }

    [Fact]
    public void All_problems_are_reported_together()
    {
        var errors = JobRules.Validate(Input(" ", "") with { TransitMin = 90, TransitMax = 60 })!;
        Assert.Equal("Company or role is required. Transit max (60 min) is less than transit min (90 min).", JobRules.Describe(errors));
    }

    [Theory]
    [InlineData(null, false)]                                // no If-Match: always saves
    [InlineData("*", false)]
    [InlineData("\"2026-12-06T10:00:00.1234567Z\"", false)]  // the version the page opened
    [InlineData("2026-12-06T10:00:00.1234567Z", false)]      // without quotes
    [InlineData("\"2026-12-06T10:00:00.1234567\"", false)]   // as read back from the database (no Z)
    [InlineData("\"2026-12-06T10:00:00.1234560Z\"", true)]   // changed since
    [InlineData("\"not a date\"", true)]
    public void A_save_is_stale_when_the_job_changed_after_it_was_opened(string? ifMatch, bool stale)
    {
        var job = new Job { UpdatedUtc = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc).AddTicks(1234567) };
        string?[] header = ifMatch is null ? [] : [ifMatch];
        Assert.Equal(stale, JobRules.IsStale(header, job));
    }
}
