using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's seasons on its page: one open at a time, its episodes read when it is opened, and for a member the
/// ticks, which the page makes: the list says what was ticked.
/// </summary>
public class SeasonListTests : PageTests
{
    private static readonly Guid Friends = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Frasier = Guid.Parse("50000000-0000-0000-0000-000000000002");
    private static readonly string SeasonsPath = $"catalog/api/v1/shows/{Friends}/seasons";
    private const string Failed = "Something went wrong on our side. Please try again.";
    private const string Unread = "This season's episodes couldn't be read just now. Try again";

    private static readonly Episode Pilot = Aired(1, "The Pilot") with { Label = EpisodeLabel.SeriesPremiere };
    private static readonly Episode Second = Aired(2, "The One with the Sonogram");
    private static readonly Episode Third = Aired(3, "The One with the Thumb");
    private static readonly Episode Finale = new(IdOf(4), Friends, 1, 4, "The One Still to Come", null, new DateTimeOffset(2099, 5, 6, 20, 0, 0, TimeSpan.Zero), 22, EpisodeLabel.SeasonFinale);

    private readonly HashSet<Guid> watched = [];
    private readonly List<(Episode Episode, bool Watched)> toggled = [];
    private readonly List<(int Season, IReadOnlyList<Guid> Aired)> seasonsMarked = [];
    private readonly List<Episode> markedUpTo = [];

    /// <summary>
    /// What the list told the page of a season it couldn't read, in order; null is "read after all".
    /// </summary>
    private readonly List<string?> said = [];

    private static Guid IdOf(int n) => Guid.Parse($"e0000000-0000-0000-0000-{n:000000000000}");

    private static Episode Aired(int number, string title) =>
        new(IdOf(number), Friends, 1, number, title, null, new DateTimeOffset(1994, 9, 21 + number, 20, 30, 0, TimeSpan.Zero), 22, EpisodeLabel.None);

    private static ShowDetail ShowWith(params SeasonSummary[] seasons) => ShowOf(Friends, seasons);

    private static ShowDetail ShowOf(Guid id, params SeasonSummary[] seasons) =>
        new(id, "Friends", null, null, null, null, ShowStatus.Ended, null, [], seasons, [], "US", [], null, null, null);

    private static readonly ShowDetail TwoSeasons = ShowWith(new SeasonSummary(1, "Season 1", 4, null), new SeasonSummary(2, "Season 2", 24, null));

    private void SeasonOneIs(params Episode[] episodes) =>
        Service.Get($"{SeasonsPath}/1", new SeasonDetail(Friends, 1, "Season 1", null, null, episodes));

    private IRenderedComponent<SeasonList> Show(ShowDetail show, int? open = null, ShowProgress? progress = null) => Render<SeasonList>(p => p
        .Add(x => x.Show, show)
        .Add(x => x.Progress, progress)
        .Add(x => x.Watched, watched)
        .Add(x => x.Open, open)
        .Add(x => x.OnToggleWatched, toggled.Add)
        .Add(x => x.OnMarkSeason, seasonsMarked.Add)
        .Add(x => x.OnMarkUpTo, markedUpTo.Add)
        .Add(x => x.OnError, said.Add));

    /// <summary>
    /// The two seasons with the first open on its four episodes, three aired and one to come.
    /// </summary>
    private IRenderedComponent<SeasonList> OpenOnSeasonOne()
    {
        SeasonOneIs(Pilot, Second, Third, Finale);
        var cut = Show(TwoSeasons, open: 1);
        cut.WaitForElement(".episode-list");
        return cut;
    }

    private static List<string> Summaries(IRenderedComponent<SeasonList> cut) => Texts(cut, "details.season > summary");

    private static List<bool> OpenSeasons(IRenderedComponent<SeasonList> cut) => [.. cut.FindAll("details.season").Select(d => d.HasAttribute("open"))];

    private static IElement Row(IRenderedComponent<SeasonList> cut, int episode) => cut.FindAll(".episode-list li")[episode - 1];

    private static string[] Buttons(IElement within) => [.. within.QuerySelectorAll("button").Select(Text)];

    [Fact]
    public void Each_season_is_listed_with_how_many_episodes_it_has()
    {
        var cut = Show(TwoSeasons);

        Assert.Equal("Seasons", Text(cut.Find("h2")));
        Assert.Equal(["Season 1 4 episodes", "Season 2 24 episodes"], Summaries(cut));
        // None is opened, or read, until one is asked for.
        Assert.Equal([false, false], OpenSeasons(cut));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void A_season_of_one_episode_is_not_counted_as_several()
    {
        var cut = Show(ShowWith(new SeasonSummary(0, "Specials", 1, null)));

        Assert.Equal(["Specials 1 episode"], Summaries(cut));
    }

    [Fact]
    public void A_season_with_no_episodes_yet_says_when_it_premieres_or_that_it_is_announced()
    {
        var cut = Show(ShowWith(
            new SeasonSummary(1, "Season 1", 0, new DateTimeOffset(2027, 3, 5, 1, 0, 0, TimeSpan.Zero)),
            new SeasonSummary(2, "Season 2", 0, null)));

        Assert.Equal(["Season 1 Premieres 5 Mar 2027", "Season 2 Announced"], Summaries(cut));
    }

    [Fact]
    public void A_season_the_member_has_started_says_how_many_they_watched_and_one_not_started_says_nothing()
    {
        var progress = new ShowProgress(Friends, WatchStatus.Watching, 28, 28, 3, 10.7, null,
            [new SeasonProgress(1, 4, 4, 3), new SeasonProgress(2, 24, 24, 0)], []);

        var cut = Show(TwoSeasons, progress: progress);

        Assert.Equal(["Season 1 4 episodes · 3 watched", "Season 2 24 episodes"], Summaries(cut));
    }

    [Fact]
    public void The_season_the_page_opens_is_read_and_lists_its_episodes()
    {
        var cut = OpenOnSeasonOne();

        Assert.Equal([true, false], OpenSeasons(cut));
        Assert.Equal([$"GET {SeasonsPath}/1"], Service.Calls);
        Assert.Equal(["S01E01", "S01E02", "S01E03", "S01E04"], Texts(cut, ".episode-list .code"));
        Assert.Equal(["The Pilot", "The One with the Sonogram", "The One with the Thumb", "The One Still to Come"], Texts(cut, ".episode-list a"));
        Assert.Equal($"episodes/{Second.Id}", Row(cut, 2).QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal(["22 Sep 1994, 20:30", "23 Sep 1994, 20:30", "24 Sep 1994, 20:30", "6 May 2099, 20:00"], Texts(cut, ".episode-list time"));
        Assert.Empty(said);
    }

    [Fact]
    public void A_premiere_and_a_finale_are_labelled_and_an_ordinary_episode_is_not()
    {
        var cut = OpenOnSeasonOne();

        Assert.Equal(["Series premiere", "Season finale"], Texts(cut, ".episode-list .tag"));
        Assert.Equal("Series premiere", Text(Row(cut, 1).QuerySelector(".tag")!));
        Assert.Null(Row(cut, 2).QuerySelector(".tag"));
    }

    [Fact]
    public void An_episode_with_no_air_date_says_it_is_to_be_announced()
    {
        SeasonOneIs(Pilot, Second with { AirsAtUtc = null });

        var cut = Show(TwoSeasons, open: 1);

        cut.WaitForAssertion(() => Assert.Equal("Date to be announced", Text(Row(cut, 2).QuerySelector("span.muted.small")!)));
    }

    [Fact]
    public void A_visitor_reads_the_episodes_with_nothing_to_tick()
    {
        var cut = OpenOnSeasonOne();

        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_member_has_a_tick_on_each_episode_set_as_the_page_has_them()
    {
        SignIn();
        watched.Add(Pilot.Id);

        var cut = OpenOnSeasonOne();

        Assert.Equal([true, false, false, false], cut.FindAll(".episode-list input[aria-label=Watched]").Select(i => i.HasAttribute("checked")));
    }

    [Fact]
    public void Ticking_and_unticking_an_episode_is_handed_to_the_page()
    {
        SignIn();
        watched.Add(Pilot.Id);
        var cut = OpenOnSeasonOne();

        Row(cut, 2).QuerySelector("input")!.Change(true);
        Row(cut, 1).QuerySelector("input")!.Change(false);

        Assert.Equal([(Second, true), (Pilot, false)], toggled);
        // The list makes no change itself.
        Assert.Equal([$"GET {SeasonsPath}/1"], Service.Calls);
    }

    [Fact]
    public void Mark_season_watched_hands_the_page_the_episodes_that_have_aired()
    {
        SignIn();
        watched.Add(Pilot.Id);
        var cut = OpenOnSeasonOne();

        cut.FindAll("button").Single(b => Text(b) == "Mark season watched").Click();

        var (season, aired) = Assert.Single(seasonsMarked);
        Assert.Equal(1, season);
        Assert.Equal([Pilot.Id, Second.Id, Third.Id], aired);
    }

    [Fact]
    public void A_season_whose_aired_episodes_are_all_watched_has_nothing_left_to_mark()
    {
        SignIn();
        watched.UnionWith([Pilot.Id, Second.Id, Third.Id]);

        var cut = OpenOnSeasonOne();

        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void Watched_up_to_here_is_on_aired_unwatched_episodes_after_the_first_and_is_handed_to_the_page()
    {
        SignIn();
        watched.Add(Second.Id);
        var cut = OpenOnSeasonOne();
        // Not on the first (that is its tick), one already watched, or one still to air.
        Assert.Empty(Buttons(Row(cut, 1)));
        Assert.Empty(Buttons(Row(cut, 2)));
        Assert.Equal(["Watched up to here"], Buttons(Row(cut, 3)));
        Assert.Empty(Buttons(Row(cut, 4)));

        Row(cut, 3).QuerySelector("button")!.Click();

        Assert.Equal([Third], markedUpTo);
    }

    [Fact]
    public void Opening_another_season_closes_the_one_open_and_reads_the_other()
    {
        Service.Get($"{SeasonsPath}/2", new SeasonDetail(Friends, 2, "Season 2", null, null,
            [Aired(1, "The One with Ross's New Girlfriend") with { Id = IdOf(21), SeasonNumber = 2 }]));
        var cut = OpenOnSeasonOne();

        cut.FindAll("details.season > summary")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["The One with Ross's New Girlfriend"], Texts(cut, "details[open] .episode-list a")));
        Assert.Equal([false, true], OpenSeasons(cut));
        Assert.Equal(["S02E01"], Texts(cut, "details[open] .episode-list .code"));
    }

    [Fact]
    public void Selecting_the_open_season_closes_it_and_opening_it_again_does_not_read_it_twice()
    {
        var cut = OpenOnSeasonOne();

        cut.FindAll("details.season > summary")[0].Click();

        Assert.Equal([false, false], OpenSeasons(cut));

        cut.FindAll("details.season > summary")[0].Click();

        Assert.Equal([true, false], OpenSeasons(cut));
        Assert.Equal(4, cut.FindAll(".episode-list li").Count);
        Assert.Equal([$"GET {SeasonsPath}/1"], Service.Calls);
    }

    [Fact]
    public void A_season_with_no_episodes_yet_has_nothing_under_it_when_opened()
    {
        var cut = Show(ShowWith(new SeasonSummary(1, "Season 1", 0, null)), open: 1);

        cut.WaitForAssertion(() => Assert.Single(Service.Calls));
        Assert.Empty(cut.FindAll("details[open] p"));
    }

    [Fact]
    public void A_season_that_can_not_be_read_tells_the_page_and_does_not_stay_loading()
    {
        Service.Fails(HttpMethod.Get, $"{SeasonsPath}/1");

        var cut = Show(TwoSeasons, open: 1);

        cut.WaitForAssertion(() => Assert.Equal([Failed], said));
        cut.WaitForAssertion(() => Assert.Equal([Unread], Texts(cut, "details[open] p")));
    }

    [Fact]
    public void A_season_that_could_not_be_read_is_read_when_asked_for_again_and_the_page_told_so()
    {
        Service.Fails(HttpMethod.Get, $"{SeasonsPath}/1");
        var cut = Show(TwoSeasons, open: 1);
        cut.WaitForAssertion(() => Assert.Equal([Unread], Texts(cut, "details[open] p")));
        SeasonOneIs(Pilot, Second);

        cut.FindAll("button").Single(b => Text(b) == "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal(["The Pilot", "The One with the Sonogram"], Texts(cut, ".episode-list a")));
        Assert.Empty(cut.FindAll("details[open] p"));
        Assert.Equal([Failed, null], said);
    }

    [Fact]
    public void A_season_that_could_not_be_read_is_read_when_it_is_closed_and_opened_again()
    {
        Service.Fails(HttpMethod.Get, $"{SeasonsPath}/1");
        var cut = Show(TwoSeasons, open: 1);
        cut.WaitForAssertion(() => Assert.Equal([Failed], said));
        SeasonOneIs(Pilot);

        cut.FindAll("details.season > summary")[0].Click();
        cut.FindAll("details.season > summary")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["The Pilot"], Texts(cut, ".episode-list a")));
        Assert.Equal([Failed, null], said);
    }

    [Fact]
    public void Another_season_read_after_one_that_failed_takes_the_pages_notice_down()
    {
        Service.Fails(HttpMethod.Get, $"{SeasonsPath}/1");
        Service.Get($"{SeasonsPath}/2", new SeasonDetail(Friends, 2, "Season 2", null, null, [Pilot with { SeasonNumber = 2 }]));
        var cut = Show(TwoSeasons, open: 1);
        cut.WaitForAssertion(() => Assert.Equal([Failed], said));

        cut.FindAll("details.season > summary")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal([Failed, null], said));
        Assert.Equal(["S02E01"], Texts(cut, "details[open] .episode-list .code"));
    }

    [Fact]
    public void A_season_the_catalog_has_nothing_for_does_not_stay_loading()
    {
        var cut = Show(TwoSeasons, open: 1);

        cut.WaitForAssertion(() => Assert.Equal([Unread], Texts(cut, "details[open] p")));
        // Nothing failed, so the page has no notice to put up.
        Assert.Empty(said);
    }

    [Fact]
    public void Without_a_connection_the_page_is_told_so()
    {
        Service.Unreachable = true;

        var cut = Show(TwoSeasons, open: 1);

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection, or try again in a moment."], said));
    }

    [Fact]
    public void A_season_the_page_names_later_is_opened_then()
    {
        SeasonOneIs(Pilot);
        var cut = Show(TwoSeasons);
        Assert.Empty(Service.Calls);

        cut.Render(p => p.Add(x => x.Open, 1));

        cut.WaitForAssertion(() => Assert.Equal(["The Pilot"], Texts(cut, ".episode-list a")));
        Assert.Equal([true, false], OpenSeasons(cut));
    }

    [Fact]
    public void A_season_the_viewer_closed_stays_closed_when_the_page_draws_again()
    {
        var cut = OpenOnSeasonOne();
        cut.FindAll("details.season > summary")[0].Click();

        // A tick, say: the page hands the list the same season to open as before.
        cut.Render(p => p.Add(x => x.Open, 1));

        Assert.Equal([false, false], OpenSeasons(cut));
    }

    [Fact]
    public void Another_show_in_the_same_place_starts_from_its_own_seasons()
    {
        var cut = OpenOnSeasonOne();
        Service.Get($"catalog/api/v1/shows/{Frasier}/seasons/1", new SeasonDetail(Frasier, 1, "Season 1", null, null,
            [Pilot with { ShowId = Frasier, Title = "The Good Son" }]));

        cut.Render(p => p.Add(x => x.Show, ShowOf(Frasier, new SeasonSummary(1, "Season 1", 1, null))).Add(x => x.Open, null));

        Assert.Equal([false], OpenSeasons(cut));
        Assert.Empty(cut.FindAll(".episode-list"));

        cut.Find("details.season > summary").Click();

        cut.WaitForAssertion(() => Assert.Equal(["The Good Son"], Texts(cut, ".episode-list a")));
    }

    [Fact]
    public void A_season_read_that_fails_for_want_of_a_session_tells_the_page_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Get, $"{SeasonsPath}/1", HttpStatusCode.Unauthorized);

        var cut = Show(TwoSeasons, open: 1);

        cut.WaitForAssertion(() => Assert.Equal(["Your session has ended. Please sign in again."], said));
    }
}
