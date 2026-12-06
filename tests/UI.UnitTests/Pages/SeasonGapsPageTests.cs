using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Season gaps: the longest waits between seasons, the shows that came back after years, and the ones still away.
/// </summary>
public class SeasonGapsPageTests : PageTests
{
    private const string Path = "catalog/api/v1/season-gaps";

    private static GapShow Gap(string title, int days, int toSeason, int from, int to, bool scheduled = false) =>
        new(Guid.NewGuid(), title, null, new SeasonGap(toSeason - 1, toSeason, new DateOnly(from, 5, 1), new DateOnly(to, 5, 1), days, scheduled), null);

    private static GapShow Away(string title, int days, DateOnly? back) => new(Guid.NewGuid(), title, null, null, new WaitingNow(new DateOnly(2025, 1, 1), days, back));

    private IRenderedComponent<SeasonGapsPage> Open()
    {
        var cut = Render<SeasonGapsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_wait_says_how_long_before_which_season_and_between_which_years()
    {
        Service.Get(Path, new SeasonGapLists(
            [Gap("Severance", 1035, 2, 2022, 2025), Gap("Euphoria", 1500, 3, 2022, 2026, scheduled: true)],
            [Gap("Futurama", 3650, 8, 2013, 2023)], []));

        var cut = Open();

        var longest = cut.FindAll("[aria-labelledby=longest-title] li > div > .small").Select(l => l.TextContent).ToList();
        Assert.Equal(["2 years 10 months before season 2 (2022 to 2025)", "4 years 1 month before season 3 (2022 to 2026), scheduled"], longest);
        Assert.Equal("10 years before season 8 (2013 to 2023)", cut.Find("[aria-labelledby=revived-title] li > div > .small").TextContent);
        Assert.Contains("None right now.", cut.Find("[aria-labelledby=waiting-title]").TextContent);
    }

    [Fact]
    public void A_show_still_away_says_since_when_and_whether_it_has_a_date()
    {
        Service.Get(Path, new SeasonGapLists([], [], [Away("The Last of Us", 400, new DateOnly(2027, 1, 12)), Away("Mindhunter", 2600, null)]));

        var cut = Open();

        Assert.Equal(["1 year 1 month since the last episode; back 12 Jan 2027", "7 years 1 month since the last episode, no date yet"],
            cut.FindAll("[aria-labelledby=waiting-title] li > div > .small").Select(l => l.TextContent));
    }

    [Fact]
    public void Lists_that_cant_be_read_say_so()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#longest-title"));
    }
}
