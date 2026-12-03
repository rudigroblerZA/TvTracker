using System.Net;
using Bunit;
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
}
