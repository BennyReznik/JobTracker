using JobTracker.Api.Models;
using JobTracker.Api.Profile;
using JobTracker.Api.Search;

namespace JobTracker.Api.Tests.Search;

/// <summary>The match percentage: the skills a posting asks for against those in the resume.</summary>
public sealed class JobMatcherTests : IDisposable
{
    private readonly TempDir _data = new();
    private readonly ResumeStore _resumes;
    private readonly JobMatcher _matcher;

    public JobMatcherTests()
    {
        _resumes = new(_data.Path);
        _matcher = new(_resumes);
        _resumes.Add("Backend", "resume.txt", "Backend developer. C#, ASP.NET Core, SQL Server, Redis, Docker, Angular, Git.");
    }

    public void Dispose() => _data.Dispose();

    private JobMatch Match(string role, string? description) =>
        _matcher.Now().Match(new FoundJob { Role = role, Description = description });

    [Fact]
    public void Everything_asked_for_is_a_full_match()
    {
        var match = Match("Senior Backend Engineer, Payments", "Requirements:\nC# and .NET\nSQL Server\nDocker");
        Assert.Equal(100, match.Percent);
        Assert.Empty(match.Missing);
        Assert.Contains("C#", match.Have);
    }

    [Fact]
    public void The_resume_that_fits_best_is_used_and_named()
    {
        const string posting = "You know Kafka.\nYou know Terraform.\nYou know C#.\nYou know Docker.";
        Assert.Null(Match("Backend Developer", posting).Resume);
        Assert.Empty(Match("Backend Developer", posting).Resumes);

        _resumes.Add("Platform", "platform.txt", "Backend developer. C#, Docker, Kafka, Terraform.");
        var match = Match("Backend Developer", posting);
        Assert.Equal((100, "Platform", false), (match.Percent, match.Resume, match.Sent));
        Assert.Equal([new("Platform", 100), new("Backend", 50)], match.Resumes);
        Assert.Empty(match.Missing);
    }

    [Fact]
    public void The_resume_that_was_sent_is_used_while_it_is_there()
    {
        const string posting = "You know Kafka.\nYou know Terraform.\nYou know C#.\nYou know Docker.";
        var better = _resumes.Add("Platform", "platform.txt", "Backend developer. C#, Docker, Kafka, Terraform.");
        JobMatch Sent(string name) => _matcher.Now().Match(Guid.NewGuid(), "Backend Developer", posting, name);

        var match = Sent("backend");
        Assert.Equal((50, "Backend", true), (match.Percent, match.Resume, match.Sent));
        Assert.Equal(["Kafka", "Terraform"], match.Missing.Order());
        Assert.Equal(["Platform", "Backend"], match.Resumes.Select(r => r.Name));

        match = Sent("Removed since");
        Assert.Equal((100, "Platform", false), (match.Percent, match.Resume, match.Sent));

        _resumes.Remove(better.Id);
        Assert.Equal(50, Sent("Platform").Percent);
    }

    [Fact]
    public void Resumes_that_fit_equally_well_go_in_the_order_they_were_added()
    {
        _resumes.Add("Copy", "copy.txt", _resumes.Find("Backend")!.Text);
        Assert.Equal("Backend", Match("Backend Developer", "C#\nDocker\nKafka").Resume);
    }

    [Fact]
    public void Says_what_is_missing()
    {
        var match = Match("Backend Developer", "You know C#.\nYou know Docker.\nYou know Kafka.\nYou know Terraform.");
        Assert.Equal(50, match.Percent);
        Assert.Equal(["Kafka", "Terraform"], match.Missing.Order());
    }

    [Fact]
    public void One_of_several_languages_is_enough()
    {
        var match = Match("Backend Engineer", "Experience with Java, Go, or C#.\nSQL\nDocker");
        Assert.Equal(100, match.Percent);

        match = Match("Backend Engineer", "Experience with Java, Go, or Python.\nSQL\nDocker");
        Assert.Equal(["Go or Java or Python"], match.Missing);
        Assert.Equal(67, match.Percent);
    }

    [Fact]
    public void Nice_to_have_counts_half()
    {
        Assert.Equal(80, Match("Backend Engineer", "C#\nDocker\nNice to have:\nKafka").Percent);
        Assert.Equal(80, Match("Backend Engineer", "C#\nDocker\nKafka - an advantage").Percent);
    }

    [Fact]
    public void Another_kind_of_work_matches_less_even_with_the_same_words()
    {
        const string text = "You sell to teams that use C#, Docker and Redis.";
        Assert.Equal(100, Match("Backend Engineer", text).Percent);
        Assert.Equal(40, Match("Account Executive", text).Percent);
    }

    [Fact]
    public void Office_words_in_a_technical_posting_do_not_count()
    {
        Assert.Equal(100, Match("Backend Engineer", "Our customers use SAP and HubSpot.\nC#\nSQL\nDocker").Percent);
        Assert.Equal(["HubSpot", "SAP"], Match("Sales Manager", "SAP\nHubSpot\nAccount management").Missing.Where(s => s is "SAP" or "HubSpot").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void No_percentage_rather_than_a_guess()
    {
        Assert.Equal("fewSkills", Match("Office Manager", "Keep the office running.").Why);
        Assert.Equal("noDescription", Match("Backend Engineer", null).Why);
        _resumes.Remove(_resumes.All()[0].Id);
        var match = Match("Backend Engineer", "C#, Docker, Redis");
        Assert.Equal((null, "noResume"), (match.Percent, match.Why));
    }

    [Fact]
    public void A_new_resume_or_description_counts_at_once()
    {
        var job = new FoundJob { Role = "Backend Engineer", Description = "Python\nDocker\nKafka" };
        Assert.Equal(33, _matcher.Now().Match(job).Percent);
        _resumes.Update(_resumes.All()[0].Id, null, null, "Backend developer. Python, Docker, Kafka.");
        Assert.Equal(100, _matcher.Now().Match(job).Percent);
        job.Description = "Python\nDocker\nKafka\nRuby";
        Assert.Equal(75, _matcher.Now().Match(job).Percent);
    }

    [Theory]
    [InlineData("JavaScript and React Native", "JavaScript,React Native")]
    [InlineData("We react quickly and express ourselves at the helm", "")]
    [InlineData("React, Node.js, ASP.NET Core, C++ and .NET", ".NET,ASP.NET,C++,Node.js,React")]
    [InlineData("Our go-to-market team. Go beyond. Ready to go", "")]
    [InlineData("Java/Go", "Go,Java")]
    [InlineData("written in Go and Rust", "Go,Rust")]
    [InlineData("Golang", "Go")]
    [InlineData("K8s on AWS, with CI/CD", "AWS,CI/CD,Kubernetes")]
    public void Finds_skills_as_whole_words(string text, string skills) =>
        Assert.Equal(skills, string.Join(",", Skills.In(text).Order(StringComparer.Ordinal)));
}
