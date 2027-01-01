using JobTracker.Api.Models;
using JobTracker.Api.Search;

namespace JobTracker.Api.Tests.Search;

/// <summary>On-site, hybrid or remote, from the board's field, the location or the posting's text.</summary>
public class WorkplacesTests
{
    [Theory]
    [InlineData("We embrace hybrid work: 3 days in office / 2 days remote.", Workplace.Hybrid)]
    [InlineData("We follow a hybrid model, mandatory 3 days/week work from office.", Workplace.Hybrid)]
    [InlineData("3 days a week in our office with lunch.", Workplace.Hybrid)]
    [InlineData("It requires in-office presence four days per week.", Workplace.Hybrid)]
    [InlineData("Three days per week in the office", Workplace.Hybrid)]
    [InlineData("About the job\nSpringfield\nHybrid\nFull-time", Workplace.Hybrid)]
    [InlineData("Location: Springfield, Israel — Hybrid, Full-time", Workplace.Hybrid)]
    [InlineData("Springfield (hybrid)", Workplace.Hybrid)]
    [InlineData("Full time | Hybrid | Springfield", Workplace.Hybrid)]
    [InlineData("Hybrid - Springfield", Workplace.Hybrid)]
    [InlineData("Work Arrangement: Hybrid (some overlap with EMEA)", Workplace.Hybrid)]
    [InlineData("Acme | Springfield | Hybrid On-site", Workplace.Hybrid)]
    [InlineData("This role does require being onsite in our Springfield office 3 days a week.", Workplace.Hybrid)]
    [InlineData("Springfield | Full Time | On-site |", Workplace.OnSite)]
    [InlineData("Great job.\n#LI-Hybrid", Workplace.Hybrid)]
    [InlineData("Springfield\nOnsite\nFull-time", Workplace.OnSite)]
    [InlineData("You work 5 days a week from the office.", Workplace.OnSite)]
    [InlineData("All of our roles are remote, however some carry a location.", Workplace.Remote)]
    [InlineData("This is a remote role that involves travel.", Workplace.Remote)]
    [InlineData("#LI-REMOTE", Workplace.Remote)]
    public void Reads_clear_wording(string text, Workplace workplace) => Assert.Equal(workplace, Workplaces.From(null, "Springfield", text));

    [Theory]
    [InlineData("Design hybrid and scalable deployments, hybrid-cloud and hybrid environments.")]
    [InlineData("A hybrid of Scrum and Kanban.")]
    [InlineData("Lead the Privileged Remote Access team. Work with remote offices.")]
    [InlineData("Travel to customer on-site meetings. 3 days of training.")]
    [InlineData("Experience in a remote or hybrid organization.")]
    [InlineData("Usage-based or hybrid pricing models.")]
    public void Other_uses_of_the_words_do_not_count(string text) => Assert.Null(Workplaces.From(null, "Springfield", text));

    [Fact]
    public void The_boards_field_comes_first_then_the_location()
    {
        Assert.Equal(Workplace.Remote, Workplaces.From(Workplace.Remote, null, "hybrid work"));
        Assert.Equal(Workplace.Remote, Workplaces.From(null, "Remote, Germany", "hybrid work"));
        // "onsite" is often just the default: days at home in the text say more.
        Assert.Equal(Workplace.Hybrid, Workplaces.From(Workplace.OnSite, null, "3 days a week in the office"));
        Assert.Equal(Workplace.OnSite, Workplaces.From(Workplace.OnSite, null, "We are a remote-first company"));
    }
}
