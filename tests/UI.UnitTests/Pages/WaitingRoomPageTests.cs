using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The waiting room: the running shows a member is caught up on, each with when it is back: the day when one is
/// set, else a forecast from the show's own past waits, else no word.
/// </summary>
public class WaitingRoomPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/waiting";

    /// <summary>
    /// Midday on a Monday, which the page is given as now.
    /// </summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public WaitingRoomPageTests() => Services.AddSingleton<TimeProvider>(new Clock());

    private static WaitingShow Episode(string title, DateTimeOffset back, string? network = null, double? renewal = null) =>
        new(Guid.NewGuid(), title, null, network, "episode", back, 2, null, null, null, false, renewal, null);

    private static WaitingShow Season(string title, int season, DateTimeOffset back) =>
        new(Guid.NewGuid(), title, null, null, "season", back, season, null, null, null, false, null, null);

    private static WaitingShow Forecast(string title, int season, bool overdue = false, double? renewal = null) =>
        new(Guid.NewGuid(), title, null, null, "forecast", null, season, new DateOnly(2027, 3, 15), new DateOnly(2027, 1, 10), new DateOnly(2027, 6, 20), overdue, renewal, null);

    private static WaitingShow Unknown(string title, double? renewal = null) =>
        new(Guid.NewGuid(), title, null, null, "unknown", null, null, null, null, null, false, renewal, null);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<WaitingRoomPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// Each show as its title and the lines under it.
    /// </summary>
    private static List<string> Lines(IRenderedComponent<WaitingRoomPage> cut) =>
        [.. cut.FindAll("ol.discovery li > div").Select(d => $"{Text(d.QuerySelector("strong")!)}: {string.Join(" | ", d.QuerySelectorAll(":scope > div.small").Select(Text))}")];

    /// <summary>
    /// The page, opened by a member once the room is in or has failed.
    /// </summary>
    private IRenderedComponent<WaitingRoomPage> Open()
    {
        SignIn();
        var cut = Render<WaitingRoomPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_shows()
    {
        Service.Get(Path, new WaitingRoom([Unknown("Severance")]));

        var cut = Render<WaitingRoomPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see when the shows you're caught up on are back.", cut.Markup));
        Assert.DoesNotContain("Severance", cut.Markup);
    }

    [Fact]
    public void A_member_caught_up_on_nothing_running_has_nothing_to_wait_for()
    {
        Service.Get(Path, new WaitingRoom([]));

        var cut = Open();

        Assert.Contains("Nothing to wait for: you aren't caught up on any running show yet.", Texts(cut, "p.muted"));
        Assert.Empty(cut.FindAll("ol"));
    }

    [Theory]
    [InlineData(0, "Next episode today")]
    [InlineData(1, "Next episode tomorrow")]
    [InlineData(2, "Next episode on Wednesday")]
    [InlineData(6, "Next episode on Sunday")]
    [InlineData(7, "Next episode on 14 December 2026")]
    [InlineData(40, "Next episode on 16 January 2027")]
    public void A_dated_episode_is_today_tomorrow_a_weekday_this_week_or_a_date(int days, string said)
    {
        Service.Get(Path, new WaitingRoom([Episode("Severance", Now.AddDays(days).AddHours(3))]));

        var cut = Open();

        Assert.Equal(said, Text(cut.Find("ol.discovery li > div > div.small")));
    }

    [Fact]
    public void A_dated_premiere_names_its_season()
    {
        Service.Get(Path, new WaitingRoom([Season("Severance", 3, Now.AddDays(1)), Season("The Bear", 5, Now.AddDays(90))]));

        var cut = Open();

        Assert.Equal(["Season 3 premieres tomorrow", "Season 5 premieres on 7 March 2027"], Texts(cut, "ol.discovery li > div > div.small"));
    }

    [Fact]
    public void A_forecast_gives_the_likely_month_and_the_range_it_could_fall_in()
    {
        Service.Get(Path, new WaitingRoom([Forecast("Severance", 3)]));

        var cut = Open();

        Assert.Equal(["Season 3 likely around March 2027 (Jan 2027 – Jun 2027)"], Texts(cut, "ol.discovery li > div > div.small"));
    }

    [Fact]
    public void A_forecast_already_past_its_range_is_overdue()
    {
        Service.Get(Path, new WaitingRoom([Forecast("Severance", 3, overdue: true)]));

        var cut = Open();

        Assert.Equal(["Season 3 is overdue: it's been longer than its usual waits"], Texts(cut, "ol.discovery li > div > div.small"));
    }

    [Fact]
    public void A_show_with_no_date_and_no_forecast_has_no_word_yet()
    {
        Service.Get(Path, new WaitingRoom([Unknown("Severance")]));

        var cut = Open();

        Assert.Equal(["No word on more yet"], Texts(cut, "ol.discovery li > div > div.small"));
    }

    [Fact]
    public void How_often_comparable_seasons_got_another_is_said_of_a_forecast_or_no_word_and_not_of_a_set_date()
    {
        Service.Get(Path, new WaitingRoom([Episode("The Bear", Now.AddDays(1), renewal: 0.9), Forecast("Severance", 3, renewal: 0.724), Unknown("Andor", 0.31), Unknown("Dark")]));

        var cut = Open();

        Assert.Equal(
        [
            "The Bear: Next episode tomorrow",
            "Severance: Season 3 likely around March 2027 (Jan 2027 – Jun 2027) | 72% of comparable seasons got another (a weak signal)",
            "Andor: No word on more yet | 31% of comparable seasons got another (a weak signal)",
            "Dark: No word on more yet"
        ], Lines(cut));
    }

    [Fact]
    public void A_show_names_its_network_when_it_has_one_and_links_to_itself()
    {
        var severance = Episode("Severance", Now, "Apple TV+");
        Service.Get(Path, new WaitingRoom([severance, Unknown("Dark")]));

        var cut = Open();

        Assert.Equal(["· Apple TV+"], Texts(cut, "ol.discovery li > div > span"));
        Assert.Equal(["Severance: Next episode today", "Dark: No word on more yet"], Lines(cut));
        Assert.All(cut.Find("ol.discovery li").QuerySelectorAll("a"), a => Assert.Equal($"shows/{severance.ShowId}", a.GetAttribute("href")));
    }

    [Fact(Skip = "BUG: today, tomorrow and the weekday are worked out on UTC days, not the member's")]
    public void The_day_an_episode_is_back_is_the_members_own()
    {
        // Three in the morning UTC on Wednesday is Tuesday evening in Los Angeles, where now is early on Monday.
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "America/Los_Angeles", "US", "en"));
        Service.Get(Path, new WaitingRoom([Episode("Severance", new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero))]));

        var cut = Open();

        Assert.Equal("Next episode tomorrow", Text(cut.Find("ol.discovery li > div > div.small")));
    }

    [Fact]
    public void Something_to_watch_while_waiting_is_offered_while_its_flag_is_on()
    {
        FlagsOn.Add(FeatureFlags.WhileYouWait);
        Service.Get(Path, new WaitingRoom([Unknown("Severance")]));

        var cut = Open();

        var link = cut.WaitForElement("a[href=while-you-wait]");
        Assert.Equal("Something to watch while you wait →", link.TextContent);
    }

    [Fact]
    public void Nothing_to_watch_while_waiting_is_offered_while_its_flag_is_off()
    {
        Service.Get(Path, new WaitingRoom([Unknown("Severance")]));

        var cut = Open();

        Assert.Empty(cut.FindAll("a[href=while-you-wait]"));
    }

    [Fact]
    public void A_room_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("ol"));
        Assert.DoesNotContain("Nothing to wait for", cut.Markup);

        Service.Get(Path, new WaitingRoom([Unknown("Severance")]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement("ol.discovery");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Loading…\" for good and says nothing")]
    public void A_room_the_service_has_no_answer_for_says_so_and_stops_loading()
    {
        // Nothing answers: the client reads the 404 as no room at all.
        SignIn();
        var cut = Render<WaitingRoomPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
