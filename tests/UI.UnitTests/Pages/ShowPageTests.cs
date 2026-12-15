using System.Net;
using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The show page: what anyone sees of a show, and for a member following it and ticking off episodes, with a
/// connection and, on the phone, without one.
/// </summary>
public class ShowPageTests : PageTests
{
    private static readonly Guid Friends = Guid.NewGuid();
    private static readonly Guid Pilot = Guid.NewGuid(), Second = Guid.NewGuid(), Third = Guid.NewGuid(), Unaired = Guid.NewGuid();

    private static readonly string ShowPath = $"catalog/api/v1/shows/{Friends}";
    private static readonly string FollowPath = $"tracking/api/v1/follows/{Friends}";
    private static readonly string ProgressPath = $"tracking/api/v1/progress/{Friends}";
    private const string WatchedPath = "tracking/api/v1/watched";

    private static Episode Episode(Guid id, int number, bool aired = true) =>
        new(id, Friends, 1, number, $"Episode {number}", null, DateTimeOffset.UtcNow.AddDays(aired ? -30 + number : 30), 22, EpisodeLabel.None);

    private static ShowProgress Progress(params Guid[] watched) =>
        new(Friends, WatchStatus.Watching, 4, 3, watched.Length, watched.Length * 100.0 / 3, null, [new SeasonProgress(1, 4, 3, watched.Length)], watched);

    /// <summary>
    /// Friends in the catalog: one season of three aired episodes and one still to air.
    /// </summary>
    private void InTheCatalog()
    {
        Service.Get(ShowPath, new ShowDetail(Friends, "Friends", "Six friends in New York.", null, null, new DateOnly(1994, 9, 22), ShowStatus.Ended,
            "NBC", ["Comedy"], [new SeasonSummary(1, "Season 1", 4, null)], [], "US", [], null, null, null));
        Service.Get($"{ShowPath}/seasons/1", new SeasonDetail(Friends, 1, "Season 1", null, null,
            [Episode(Pilot, 1), Episode(Second, 2), Episode(Third, 3), Episode(Unaired, 4, aired: false)]));
    }

    private void Following(params Guid[] watched)
    {
        SignIn();
        Service.Get(FollowPath, new Follow(Friends, "Friends", null, ShowStatus.Ended, WatchStatus.Watching, watched.Length, 3, DateTime.UnixEpoch));
        Service.Get(ProgressPath, Progress(watched));
    }

    private IRenderedComponent<ShowPage> Open()
    {
        var cut = Render<ShowPage>(p => p.Add(page => page.Id, Friends));
        cut.WaitForElement("ul.episode-list");
        return cut;
    }

    /// <summary>
    /// The ids of the episodes ticked, by their place in the season.
    /// </summary>
    private static int[] Ticked(IRenderedComponent<ShowPage> cut) =>
        [.. cut.FindAll("ul.episode-list input[type=checkbox]").Select((box, i) => (box, i)).Where(b => b.box.HasAttribute("checked")).Select(b => b.i + 1)];

    [Fact]
    public void A_show_that_isnt_in_the_catalog_says_so()
    {
        var cut = Render<ShowPage>(p => p.Add(page => page.Id, Friends));

        cut.WaitForAssertion(() => Assert.Contains("This show isn't in the catalog.", cut.Markup));
    }

    [Fact]
    public void A_catalog_that_cant_be_reached_says_so_instead_of_that_the_show_is_missing()
    {
        Service.Fails(HttpMethod.Get, ShowPath);

        var cut = Render<ShowPage>(p => p.Add(page => page.Id, Friends));

        cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("isn't in the catalog", cut.Markup);
    }

    [Fact]
    public void Tmdbs_rating_links_to_the_shows_page_there_with_tmdbs_notice()
    {
        InTheCatalog();
        Assert.Empty(Open().FindAll("a.tmdb-rating"));

        Service.Get(ShowPath, new ShowDetail(Friends, "Friends", null, null, null, new DateOnly(1994, 9, 22), ShowStatus.Ended,
            "NBC", ["Comedy"], [new SeasonSummary(1, "Season 1", 4, null)], [], "US", [], null, null, null,
            Tmdb: new TmdbRating(8.4, 7500, "https://www.themoviedb.org/tv/1668")));
        var rating = Open().Find("a.tmdb-rating");

        Assert.Equal("TMDB 8.4 (7500)", rating.TextContent);
        Assert.Equal("https://www.themoviedb.org/tv/1668", rating.GetAttribute("href"));
        Assert.Equal("This product uses the TMDB API but is not endorsed or certified by TMDB.", rating.GetAttribute("title"));
    }

    [Fact]
    public void The_page_links_to_its_sections_each_of_which_has_its_anchor()
    {
        InTheCatalog();

        var cut = Open();

        // Nowhere to watch and no cast, so no link to either; whether "Insights" shows is the stylesheet's to say.
        var links = cut.FindAll("nav.show-jump a").Select(a => a.GetAttribute("href")!).ToList();
        Assert.Equal([$"shows/{Friends}#seasons", $"shows/{Friends}#insights"], links);
        Assert.All(links, href => Assert.Single(cut.FindAll($"span.jump-anchor#{href[(href.IndexOf('#') + 1)..]}")));
        // What the stylesheet goes by: with no insights, their anchor is followed by the next anchor, not a section.
        Assert.Empty(cut.FindAll("#insights + section"));
        Assert.Single(cut.FindAll("#insights + span.jump-anchor#where-to-watch"));
    }

    [Fact]
    public void A_show_with_somewhere_to_watch_it_links_to_where()
    {
        Service.Get(ShowPath, new ShowDetail(Friends, "Friends", "Six friends in New York.", null, null, new DateOnly(1994, 9, 22), ShowStatus.Ended,
            "NBC", ["Comedy"], [new SeasonSummary(1, "Season 1", 4, null)], [], "US", [], null, null, null, JustWatchUrl: "https://www.justwatch.com/us/tv-show/friends"));
        Service.Get($"{ShowPath}/seasons/1", new SeasonDetail(Friends, 1, "Season 1", null, null, [Episode(Pilot, 1)]));

        var cut = Open();

        Assert.Contains($"shows/{Friends}#where-to-watch", cut.FindAll("nav.show-jump a").Select(a => a.GetAttribute("href")));
        Assert.Single(cut.FindAll("#where-to-watch + section"));
    }

    [Fact]
    public void Anyone_sees_the_show_and_its_latest_season_and_is_asked_to_sign_in_to_follow_it()
    {
        InTheCatalog();

        var cut = Open();

        Assert.Equal("Friends", cut.Find("h1").TextContent);
        Assert.Contains("1994 · NBC · Ended", cut.Find(".show-hero-body").TextContent);
        Assert.Equal(4, cut.FindAll("ul.episode-list > li").Count);
        Assert.Contains("Sign in to follow this show", cut.Markup);
        Assert.Empty(cut.FindAll("ul.episode-list input"));
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("GET tracking/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_member_who_doesnt_follow_it_can_and_then_chooses_a_status_instead()
    {
        InTheCatalog();
        SignIn();
        Service.On(HttpMethod.Post, FollowPath, _ => Service.Json(new Follow(Friends, "Friends", null, ShowStatus.Ended, WatchStatus.PlanToWatch, 0, 3, DateTime.UnixEpoch)));
        var cut = Open();

        cut.FindAll(".actions button").Single(b => b.TextContent == "Plan to watch").Click();

        cut.WaitForElement(".actions select");
        Assert.DoesNotContain(cut.FindAll(".actions button"), b => b.TextContent == "Follow");
        Assert.Contains($"\"status\":{(int)WatchStatus.PlanToWatch}", Assert.Single(Service.Sent(HttpMethod.Post, FollowPath)));
    }

    [Fact]
    public void A_follower_sees_what_they_have_watched_ticked_and_their_progress()
    {
        InTheCatalog();
        Following(Pilot, Second);

        var cut = Open();

        Assert.Equal([1, 2], Ticked(cut));
        Assert.Contains("2 of 3 aired episodes", cut.Find(".episodes-at-a-glance").TextContent);
    }

    [Fact]
    public void Ticking_an_episode_sends_it_and_shows_what_the_service_then_says()
    {
        InTheCatalog();
        Following(Pilot);
        Service.On(HttpMethod.Post, WatchedPath, _ =>
        {
            Service.Get(ProgressPath, Progress(Pilot, Second));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = Open();

        cut.FindAll("ul.episode-list input[type=checkbox]")[1].Change(true);

        cut.WaitForAssertion(() => Assert.Contains("2 of 3 aired episodes", cut.Find(".episodes-at-a-glance").TextContent));
        Assert.Equal([1, 2], Ticked(cut));
        Assert.Contains(Second.ToString(), Assert.Single(Service.Sent(HttpMethod.Post, WatchedPath)));
    }

    [Fact]
    public void Unticking_an_episode_takes_the_mark_away()
    {
        InTheCatalog();
        Following(Pilot);
        Service.On(HttpMethod.Delete, $"{WatchedPath}/{Pilot}", _ =>
        {
            Service.Get(ProgressPath, Progress());
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = Open();

        cut.FindAll("ul.episode-list input[type=checkbox]")[0].Change(false);

        cut.WaitForAssertion(() => Assert.Empty(Ticked(cut)));
        Assert.Contains($"DELETE {WatchedPath}/{Pilot}", Service.Calls);
    }

    [Fact]
    public void A_season_is_marked_whole_by_its_number_and_only_what_has_aired_is_ticked()
    {
        InTheCatalog();
        Following();
        Service.On(HttpMethod.Post, WatchedPath, _ =>
        {
            Service.Get(ProgressPath, Progress(Pilot, Second, Third));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = Open();

        cut.FindAll("button").Single(b => b.TextContent == "Mark season watched").Click();

        cut.WaitForAssertion(() => Assert.Equal([1, 2, 3], Ticked(cut)));
        Assert.Contains("\"seasonNumber\":1", Assert.Single(Service.Sent(HttpMethod.Post, WatchedPath)));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent == "Mark season watched");
    }

    [Fact]
    public void A_follow_the_service_refuses_is_said()
    {
        InTheCatalog();
        SignIn();
        Service.Fails(HttpMethod.Post, FollowPath);
        var cut = Open();

        cut.FindAll(".actions button").Single(b => b.TextContent == "Follow").Click();

        cut.WaitForElement("[role=alert]");
    }

    [Fact]
    public void A_tick_the_service_refuses_is_said()
    {
        InTheCatalog();
        Following();
        Service.Fails(HttpMethod.Post, WatchedPath);
        var cut = Open();

        cut.FindAll("ul.episode-list input[type=checkbox]")[0].Change(true);

        cut.WaitForElement("[role=alert]");
    }

    [Fact]
    public void On_the_phone_without_a_connection_ticks_stay_as_they_were_made_and_wait_to_be_sent()
    {
        OnThePhone();
        InTheCatalog();
        Following(Pilot);
        var cut = Open();

        Service.Unreachable = true;
        cut.FindAll("ul.episode-list input[type=checkbox]")[1].Change(true);
        cut.WaitForAssertion(() => Assert.Equal([1, 2], Ticked(cut)));
        cut.FindAll("ul.episode-list input[type=checkbox]")[0].Change(false);

        cut.WaitForAssertion(() => Assert.Equal([2], Ticked(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal((true, 2), (Connection.IsOffline, Connection.Pending));
    }

    [Fact]
    public void On_the_phone_without_a_connection_a_season_marked_whole_stays_ticked_on_its_page()
    {
        OnThePhone();
        InTheCatalog();
        Following();
        var cut = Open();

        Service.Unreachable = true;
        cut.FindAll("button").Single(b => b.TextContent == "Mark season watched").Click();

        cut.WaitForAssertion(() => Assert.Equal([1, 2, 3], Ticked(cut)));
        Assert.Contains("\"seasonNumber\":1", Assert.Single(Phone.Queue).Body);
    }

    [Fact]
    public void On_the_phone_without_a_connection_a_show_opened_before_is_shown_from_what_was_saved()
    {
        OnThePhone();
        InTheCatalog();
        Following(Pilot);
        Open().Dispose();

        Service.Unreachable = true;
        var cut = Open();

        Assert.Equal("Friends", cut.Find("h1").TextContent);
        Assert.Equal([1], Ticked(cut));
        Assert.True(Connection.IsOffline);
    }

    private static readonly Guid Comedies = Guid.NewGuid();

    /// <summary>
    /// Friends with two seasons, the second the latest, and on two services: one that streams it and one that rents it.
    /// </summary>
    private void InTheCatalogOnServices()
    {
        Service.Get(ShowPath, new ShowDetail(Friends, "Friends", null, null, null, null, ShowStatus.Ended, null, [],
            [new SeasonSummary(1, "Season 1", 1, null), new SeasonSummary(2, "Season 2", 1, null)], [], "GB",
            [new WatchProvider("Rentals", WatchProviderType.Rent, "https://rentals.example/friends", WatchLink.Site),
             new WatchProvider("Streamly", WatchProviderType.Stream, "https://streamly.example/friends", WatchLink.Title)], null, null, null));
        Service.Get($"{ShowPath}/seasons/1", new SeasonDetail(Friends, 1, "Season 1", null, null, [Episode(Pilot, 1)]));
        Service.Get($"{ShowPath}/seasons/2", new SeasonDetail(Friends, 2, "Season 2", null, null, [Episode(Second, 1) with { SeasonNumber = 2, Title = "The second season's first" }]));
    }

    [Fact]
    public void Where_to_watch_lists_the_services_with_their_own_links_and_the_first_that_streams_it_is_the_button_up_top()
    {
        FlagsOn.Add(FeatureFlags.WatchNow);
        InTheCatalogOnServices();

        var cut = Open();

        var button = cut.Find(".watch-now a.btn");
        Assert.Equal(("▶ Watch on Streamly", "https://streamly.example/friends"), (button.TextContent, button.GetAttribute("href")));
        Assert.Equal(["Rentals", "▶ Watch on Streamly"], cut.FindAll("ul.providers a").Select(a => a.TextContent));
        Assert.DoesNotContain("sponsored", button.GetAttribute("rel"));
        Assert.Empty(cut.FindAll(".affiliate-disclosure, .affiliate-note"));
    }

    [Fact]
    public void With_affiliate_links_on_the_links_go_through_the_web_app_and_say_that_they_may_earn()
    {
        FlagsOn.Add(FeatureFlags.WatchNow);
        FlagsOn.Add(FeatureFlags.Affiliates);
        InTheCatalogOnServices();

        var cut = Open();

        var button = cut.Find(".watch-now a.btn");
        Assert.Equal($"https://tv.example/go/{Friends}?provider=Streamly&type={(int)WatchProviderType.Stream}&region=GB&surface=watch-now", button.GetAttribute("href"));
        Assert.Contains("sponsored", button.GetAttribute("rel"));
        Assert.All(cut.FindAll("ul.providers a"), a => Assert.Contains("surface=where-to-watch", a.GetAttribute("href")));
        Assert.Single(cut.FindAll(".affiliate-note"));
        Assert.Single(cut.FindAll(".affiliate-disclosure"));
    }

    [Fact]
    public void The_latest_season_is_open_and_opening_another_reads_it_and_closes_the_first()
    {
        InTheCatalogOnServices();
        var cut = Open();
        Assert.Contains("The second season's first", cut.Find("ul.episode-list").TextContent);
        Assert.DoesNotContain(Service.Calls, c => c.EndsWith("/seasons/1", StringComparison.Ordinal));

        cut.FindAll("details.season > summary")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("ul.episode-list").Count));
        Assert.Equal([true, false], cut.FindAll("details.season").Select(d => d.HasAttribute("open")));
    }

    [Fact]
    public void A_season_that_cant_be_read_when_opened_is_said_and_the_page_stays()
    {
        InTheCatalogOnServices();
        var cut = Open();
        Service.Fails(HttpMethod.Get, $"{ShowPath}/seasons/1");

        cut.FindAll("details.season > summary")[0].Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal("Friends", cut.Find("h1").TextContent);
    }

    [Fact]
    public void A_season_read_after_all_takes_its_notice_down()
    {
        InTheCatalogOnServices();
        var cut = Open();
        Service.Fails(HttpMethod.Get, $"{ShowPath}/seasons/1");
        cut.FindAll("details.season > summary")[0].Click();
        cut.WaitForElement("[role=alert]");

        // Closed, then opened again, with the catalog back.
        Service.Get($"{ShowPath}/seasons/1", new SeasonDetail(Friends, 1, "Season 1", null, null, [Episode(Pilot, 1)]));
        cut.FindAll("details.season > summary")[0].Click();
        cut.FindAll("details.season > summary")[0].Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=alert]")));
    }

    [Fact]
    public void A_follower_changes_the_status_mutes_it_puts_it_in_a_list_and_unfollows()
    {
        InTheCatalog();
        Following();
        Service.Get("tracking/api/v1/lists", new[] { new ListSummary(Comedies, "Comedies", null, 0, DateTime.UnixEpoch) });
        var cut = Open();

        cut.Find(".actions select").Change(WatchStatus.Paused.ToString());
        cut.WaitForAssertion(() => Assert.Contains($"\"status\":{(int)WatchStatus.Paused}", Assert.Single(Service.Sent(HttpMethod.Put, $"{FollowPath}/status"))));
        Assert.Equal(WatchStatus.Paused.ToString(), cut.Find(".actions select").GetAttribute("value"));

        cut.Find(".actions input[type=checkbox]").Change(true);
        cut.WaitForAssertion(() => Assert.Contains("\"muted\":true", Assert.Single(Service.Sent(HttpMethod.Put, $"notifications/api/v1/shows/{Friends}/preferences"))));

        cut.Find(".actions select[aria-label='Add to list']").Change(Comedies.ToString());
        cut.WaitForAssertion(() => Assert.Contains("Added to Comedies.", cut.Find(".actions").TextContent));
        Assert.Contains(Friends.ToString(), Assert.Single(Service.Sent(HttpMethod.Post, $"tracking/api/v1/lists/{Comedies}/items")));

        cut.FindAll(".actions button").Single(b => b.TextContent == "Unfollow").Click();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".actions button"), b => b.TextContent == "Follow"));
        Assert.Contains($"DELETE {FollowPath}", Service.Calls);
    }
}
