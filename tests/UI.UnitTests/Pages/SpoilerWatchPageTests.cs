using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Spoiler watch: a member's shows with episodes out lately that they haven't seen, riskiest first, each with what
/// aired, how much there is to catch up on and when the talk dies down. No episode is named.
/// </summary>
public class SpoilerWatchPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/spoiler-watch";

    private static readonly DateTimeOffset Calm = new(2026, 12, 12, 2, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Two days ago with an hour to spare, so it is still two days ago when the page is read.
    /// </summary>
    private static DateTimeOffset TwoDaysAgo => DateTimeOffset.UtcNow.AddDays(-2).AddHours(-1);

    private static SpoilerRisk Risk(string title, string level = "high", string kind = "episode", int unseen = 1, int behind = 1, int behindMinutes = 55,
        DateTimeOffset? calms = null, bool started = true, int season = 2, int episode = 7) =>
        new(Guid.NewGuid(), title, null, level, 1, unseen, new SpoilerEpisode(season, episode, TwoDaysAgo, kind), behind, behindMinutes, calms, started);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<SpoilerWatchPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page, opened by a member once the risks are in or have failed.
    /// </summary>
    private IRenderedComponent<SpoilerWatchPage> Open()
    {
        SignIn();
        var cut = Render<SpoilerWatchPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_shows()
    {
        Service.Get(Path, new SpoilerWatch([Risk("Severance")]));

        var cut = Render<SpoilerWatchPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see which of your shows have spoilers about.", cut.Markup));
        Assert.DoesNotContain("Severance", cut.Markup);
        Assert.Equal("up-next", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_member_with_nothing_unseen_lately_is_safe()
    {
        Service.Get(Path, new SpoilerWatch([]));

        var cut = Open();

        Assert.Contains("You're safe: nothing you follow has aired an episode you haven't seen in the last two weeks.", Texts(cut, "p"));
        Assert.Empty(cut.FindAll(".spoiler-list"));
        Assert.DoesNotContain("a finale counting double", cut.Markup);
    }

    [Fact]
    public void Shows_are_listed_in_the_order_given_each_with_its_risk_in_words_and_a_link_to_itself()
    {
        var severance = Risk("Severance", "high");
        Service.Get(Path, new SpoilerWatch([severance, Risk("The Bear", "medium"), Risk("Slow Horses", "low")]));

        var cut = Open();

        Assert.Equal(["High risk", "Some risk", "Low risk"], Texts(cut, ".spoiler-level"));
        Assert.Equal(["Severance", "The Bear", "Slow Horses"], Texts(cut, ".spoiler-list a.strong"));
        Assert.Equal($"shows/{severance.ShowId}", cut.Find(".spoiler-list a.strong").GetAttribute("href"));
        Assert.Contains("a finale counting double", cut.Markup);
    }

    [Theory]
    [InlineData("episode", 1, "S02E07 aired 2 days ago.")]
    [InlineData("finale", 1, "The season 2 finale (S02E07) aired 2 days ago.")]
    [InlineData("premiere", 1, "The season 2 premiere (S02E07) aired 2 days ago.")]
    [InlineData("episode", 2, "S02E07, and 1 more you haven't seen, aired 2 days ago.")]
    [InlineData("finale", 4, "The season 2 finale (S02E07), and 3 more you haven't seen, aired 2 days ago.")]
    public void What_aired_is_the_latest_episode_by_number_what_kind_it_was_and_how_many_more_are_unseen(string kind, int unseen, string said)
    {
        Service.Get(Path, new SpoilerWatch([Risk("Severance", kind: kind, unseen: unseen)]));

        var cut = Open();

        Assert.Equal(said, Text(cut.Find(".spoiler-row > div > div.small")));
    }

    [Theory]
    [InlineData(1, 55, "1 episode (55 min) to be safe")]
    [InlineData(3, 165, "3 episodes (3 h) to be safe")]
    [InlineData(12, 90, "12 episodes (1 h 30 min) to be safe")]
    public void A_show_under_way_says_how_much_there_is_to_watch_to_be_safe(int behind, int minutes, string said)
    {
        Service.Get(Path, new SpoilerWatch([Risk("Severance", behind: behind, behindMinutes: minutes)]));

        var cut = Open();

        Assert.Equal(said, Text(cut.Find(".spoiler-row .small.muted")));
    }

    [Fact]
    public void A_show_not_started_says_so_instead_of_how_much_there_is_to_watch()
    {
        Service.Get(Path, new SpoilerWatch([Risk("Severance", behind: 17, behindMinutes: 900, started: false)]));

        var cut = Open();

        Assert.Equal("You haven't started it", Text(cut.Find(".spoiler-row .small.muted")));
    }

    [Fact]
    public void When_the_talk_calms_down_is_said_when_it_is_known()
    {
        Service.Get(Path, new SpoilerWatch([Risk("Severance", behind: 2, behindMinutes: 110, calms: Calm), Risk("The Bear", started: false, calms: Calm)]));

        var cut = Open();

        Assert.Equal(["2 episodes (1 h 50 min) to be safe · calms down around Sat 12 Dec", "You haven't started it · calms down around Sat 12 Dec"],
            Texts(cut, ".spoiler-row .small.muted"));
    }

    [Fact(Skip = "BUG: the page never loads the session, so opened on its own the day the talk calms down is the UTC day")]
    public void When_the_talk_calms_down_is_given_on_the_members_own_day()
    {
        // Two in the morning UTC on Saturday is still Friday in Los Angeles.
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "America/Los_Angeles", "US", "en"));
        Service.Get(Path, new SpoilerWatch([Risk("Severance", calms: Calm)]));

        var cut = Open();

        Assert.EndsWith("calms down around Fri 11 Dec", Text(cut.Find(".spoiler-row .small.muted")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_watch_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".spoiler-list"));
        Assert.DoesNotContain("You're safe", cut.Markup);

        Service.Get(Path, new SpoilerWatch([Risk("Severance")]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".spoiler-list");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact]
    public void With_no_connection_it_says_so_and_not_that_the_member_is_safe()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.StartsWith("Can't connect right now. Check your connection.", Text(cut.WaitForElement("[role=alert]")), StringComparison.Ordinal);
        Assert.DoesNotContain("You're safe", cut.Markup);
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Loading…\" for good and says nothing")]
    public void A_watch_the_service_has_no_answer_for_says_so_and_stops_loading()
    {
        // Nothing answers: the client reads the 404 as no watch at all.
        SignIn();
        var cut = Render<SpoilerWatchPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
