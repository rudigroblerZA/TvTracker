using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Episode lengths: the shows whose typical episode grew or shrank between their first season and their latest.
/// </summary>
public class EpisodeLengthsPageTests : PageTests
{
    private const string Path = "catalog/api/v1/episode-lengths";

    private IRenderedComponent<EpisodeLengthsPage> Open()
    {
        var cut = Render<EpisodeLengthsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_change_is_given_in_minutes_and_as_a_share_with_the_season_it_jumped_at()
    {
        Service.Get(Path, new EpisodeLengthLists(
            [new LengthChange(Guid.NewGuid(), "Stranger Things", null, 1, 50, 4, 78, 0.56, new SeasonJump(3, 4, 55, 78))],
            [new LengthChange(Guid.NewGuid(), "The Orville", null, 1, 44, 2, 30, -0.32, null)]));

        var cut = Open();

        var longer = cut.Find("[aria-labelledby=longer-title] li").TextContent;
        Assert.Contains("50 → 78 min (+56%), season 1 to 4", longer);
        Assert.Contains("Biggest change: season 4, 55 → 78 min", longer);
        var shorter = cut.Find("[aria-labelledby=shorter-title] li").TextContent;
        Assert.Contains("44 → 30 min (-32%), season 1 to 2", shorter);
        Assert.DoesNotContain("Biggest change", shorter);
    }

    [Fact]
    public void A_list_with_nothing_in_it_says_so()
    {
        Service.Get(Path, new EpisodeLengthLists([], []));

        var cut = Open();

        Assert.Contains("No show's episodes grew enough to count.", cut.Markup);
        Assert.Contains("No show's episodes shrank enough to count.", cut.Markup);
    }

    [Fact]
    public void Lists_that_cant_be_read_say_so_and_can_be_tried_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForElement("[role=alert]");

        Service.Get(Path, new EpisodeLengthLists([], []));
        cut.Find("[role=alert] button").Click();

        cut.WaitForElement("#longer-title");
        Assert.Empty(cut.FindAll("[role=alert]"));
    }
}
