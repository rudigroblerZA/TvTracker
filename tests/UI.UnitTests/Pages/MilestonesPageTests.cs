using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Milestones: the shows about to air their 100th, 200th… episode, and the ones that just did.
/// </summary>
public class MilestonesPageTests : PageTests
{
    private const string Path = "catalog/api/v1/milestones";

    /// <summary>
    /// Noon today, so a number of days from it is that many days on the calendar whatever the time the test runs.
    /// </summary>
    private static readonly DateTimeOffset Noon = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);

    private static Milestone Episode(string title, int number, int days) => new(Guid.NewGuid(), title, null, number, 5, 12, Noon.AddDays(days), true);

    private IRenderedComponent<MilestonesPage> Open()
    {
        var cut = Render<MilestonesPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Each_milestone_says_which_episode_it_is_and_how_far_off()
    {
        Service.Get(Path, new Milestones(
            [Episode("Grey's Anatomy", 451, 0), Episode("NCIS", 502, 1), Episode("The Rookie", 103, 9)],
            [Episode("Chicago Fire", 300, -1), Episode("Law & Order", 511, -12)]));

        var cut = Open();

        var rows = cut.FindAll(".length-list li").Select(li => li.TextContent.ReplaceLineEndings(" ")).ToList();
        Assert.Contains("451st episode · S05E12", rows[0]);
        Assert.EndsWith(", today", rows[0].TrimEnd());
        Assert.Contains("502nd episode", rows[1]);
        Assert.EndsWith(", tomorrow", rows[1].TrimEnd());
        Assert.Contains("103rd episode", rows[2]);
        Assert.EndsWith(", in 9 days", rows[2].TrimEnd());
        Assert.Contains("300th episode", rows[3]);
        Assert.EndsWith(", yesterday", rows[3].TrimEnd());
        Assert.Contains("511th episode", rows[4]);
        Assert.EndsWith(", 12 days ago", rows[4].TrimEnd());
    }

    [Fact]
    public void With_none_coming_or_reached_each_list_says_so()
    {
        Service.Get(Path, new Milestones([], []));

        var cut = Open();

        Assert.Contains("No milestone episode is scheduled in the next four months.", cut.Find("[aria-labelledby=upcoming-title]").TextContent);
        Assert.Contains("None in the last 30 days.", cut.Find("[aria-labelledby=reached-title]").TextContent);
    }

    [Fact]
    public void Every_kind_of_show_is_asked_for_only_when_ticked()
    {
        Service.Get(Path, new Milestones([], []));
        var cut = Open();
        Assert.Equal([""], Service.Queries(Path));

        Service.Get(Path, new Milestones([Episode("The Tonight Show", 2000, 4)], []));
        cut.Find("input[type=checkbox]").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("2000th episode", cut.Markup));
        Assert.Equal("all=true", Service.Queries(Path)[^1]);
    }

    [Fact]
    public void Milestones_that_cant_be_read_say_so_and_can_be_tried_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForElement("[role=alert]");

        Service.Get(Path, new Milestones([Episode("NCIS", 500, 2)], []));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Contains("500th episode", cut.Markup));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_session_that_ended_is_reported_on_the_page_like_any_failed_read()
    {
        Service.Fails(HttpMethod.Get, Path, System.Net.HttpStatusCode.Unauthorized);
        SignIn();

        var cut = Open();

        cut.WaitForElement("[role=alert]");
    }
}
