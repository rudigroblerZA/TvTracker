using System.Net;
using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The Up Next page: the next episode of each show being watched, marking one watched, and what it does when a
/// service fails or there is no connection.
/// </summary>
public class UpNextTests : PageTests
{
    private const string UpNextPath = "tracking/api/v1/up-next";
    private const string WatchedPath = "tracking/api/v1/watched";

    private static readonly Guid Friends = Guid.NewGuid(), Frasier = Guid.NewGuid();
    private static readonly Guid Pilot = Guid.NewGuid(), Second = Guid.NewGuid(), Finale = Guid.NewGuid();

    private static UpNextItem Next(Guid show, string title, Guid episode, int number, int remaining = 3, bool aired = true) =>
        new(show, title, null, new EpisodeRef(episode, show, 1, number, "An episode", null, 22), aired, remaining, 0, 3);

    [Fact]
    public void Signed_out_it_asks_to_sign_in_and_lists_nothing()
    {
        var cut = Render<UpNext>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see the next episode", cut.Markup));
        Assert.Empty(cut.FindAll("ul.up-next"));
    }

    [Fact]
    public void Each_show_has_its_next_episode_and_how_many_are_left_to_watch()
    {
        SignIn();
        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1), Next(Frasier, "Frasier", Finale, 24, remaining: 1) });

        var cut = Render<UpNext>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("ul.up-next > li").Count));
        var rows = cut.FindAll("ul.up-next > li");
        Assert.Contains("Friends", rows[0].TextContent);
        Assert.Contains("S01E01", rows[0].TextContent);
        Assert.Contains("3 episodes to watch", rows[0].TextContent);
        Assert.Contains("S01E24", rows[1].TextContent);
        Assert.Contains("1 episode to watch", rows[1].TextContent);
    }

    [Fact]
    public void An_episode_that_hasnt_aired_cant_be_marked_watched()
    {
        SignIn();
        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1, aired: false) });

        var cut = Render<UpNext>();

        cut.WaitForAssertion(() => Assert.Contains("Airs", cut.Find("ul.up-next > li").TextContent));
        Assert.Empty(cut.FindAll("ul.up-next button"));
    }

    [Fact]
    public void With_nothing_left_it_says_so_and_points_to_search()
    {
        SignIn();
        Service.Get(UpNextPath, Array.Empty<UpNextItem>());

        var cut = Render<UpNext>();

        cut.WaitForAssertion(() => Assert.Contains("You're all caught up", cut.Find(".empty-state").TextContent));
    }

    [Fact]
    public void Marking_an_episode_watched_sends_it_and_shows_what_the_service_then_says_is_next()
    {
        SignIn();
        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1) });
        Service.On(HttpMethod.Post, WatchedPath, _ =>
        {
            Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Second, 2, remaining: 2) });
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = Render<UpNext>();
        cut.WaitForElement("ul.up-next button");

        cut.Find("ul.up-next button").Click();

        cut.WaitForAssertion(() => Assert.Contains("S01E02", cut.Find("ul.up-next > li").TextContent));
        Assert.Contains(Pilot.ToString(), Assert.Single(Service.Sent(HttpMethod.Post, WatchedPath)));
    }

    [Fact]
    public void A_mark_the_service_refuses_is_said_and_the_episode_stays()
    {
        SignIn();
        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1) });
        Service.Fails(HttpMethod.Post, WatchedPath);
        var cut = Render<UpNext>();
        cut.WaitForElement("ul.up-next button");

        cut.Find("ul.up-next button").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Contains("S01E01", cut.Find("ul.up-next > li").TextContent);
    }

    [Fact]
    public void A_panel_whose_service_fails_doesnt_take_the_list_down()
    {
        SignIn();
        FlagsOn.UnionWith([FeatureFlags.Refresher, FeatureFlags.CatchUp]);
        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1) });
        Service.Fails(HttpMethod.Get, "analytics/api/v1/me/refreshers");
        Service.Fails(HttpMethod.Get, "analytics/api/v1/me/catch-ups");

        var cut = Render<UpNext>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("ul.up-next > li")));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Empty(cut.FindAll(".back-after-break, .before-premiere"));
    }

    [Fact]
    public void While_a_panels_flag_is_off_its_service_isnt_asked()
    {
        SignIn();
        Service.Get(UpNextPath, Array.Empty<UpNextItem>());

        var cut = Render<UpNext>();

        cut.WaitForElement(".empty-state");
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("GET analytics/", StringComparison.Ordinal));
    }

    [Fact]
    public void When_the_list_cant_be_read_it_says_so_and_trying_again_reads_it()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, UpNextPath);
        var cut = Render<UpNext>();
        cut.WaitForElement("[role=alert]");

        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1) });
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("ul.up-next > li")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void On_the_phone_without_a_connection_an_episode_marked_watched_leaves_the_list_and_waits_to_be_sent()
    {
        OnThePhone();
        SignIn();
        Service.Get(UpNextPath, new[] { Next(Friends, "Friends", Pilot, 1), Next(Frasier, "Frasier", Finale, 24) });
        var cut = Render<UpNext>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("ul.up-next > li").Count));

        Service.Unreachable = true;
        cut.Find("ul.up-next button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Frasier", Assert.Single(cut.FindAll("ul.up-next > li")).TextContent));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal((true, 1), (Connection.IsOffline, Connection.Pending));
        Assert.Contains(Pilot.ToString(), Assert.Single(Phone.Queue).Body);
    }
}
