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
        _resumes.Set("resume.txt", "Backend developer. C#, ASP.NET Core, SQL Server, Redis, Docker, Angular, Git.");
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
        _resumes.Clear();
        var match = Match("Backend Engineer", "C#, Docker, Redis");
        Assert.Equal((null, "noResume"), (match.Percent, match.Why));
    }

    [Fact]
    public void A_new_resume_or_description_counts_at_once()
    {
        var job = new FoundJob { Role = "Backend Engineer", Description = "Python\nDocker\nKafka" };
        Assert.Equal(33, _matcher.Now().Match(job).Percent);
        _resumes.Set("resume.txt", "Backend developer. Python, Docker, Kafka.");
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
