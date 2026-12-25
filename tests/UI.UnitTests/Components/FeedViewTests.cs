using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The Feed view of My shows: what the people a member follows watched, finished, followed and rated, newest
/// first and older on request, under how many they follow and who is asking to follow them.
/// </summary>
public class FeedViewTests : PageTests
{
    private const string MePath = "social/api/v1/me/social";
    private const string FeedPath = "social/api/v1/feed";
    private const string Failed = "Something went wrong on our side. Please try again.";
    private const string Empty = "Nothing here yet. Follow people, and what they watch, finish, follow and rate shows up here.";

    private static readonly Guid Severance = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly DateTime Earlier = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static readonly MySocial Ann = new("ann", "Ann", ShareActivity: true, Followers: 2, Following: 3);

    private static Guid IdOf(int n) => Guid.Parse($"f0000000-0000-0000-0000-{n:000000000000}");

    /// <summary>
    /// Something Sam did to Severance five minutes ago, and a little: not on the turn of a minute.
    /// </summary>
    private static FeedItem Did(string kind, int n = 1, int episodes = 0, EpisodeCode? first = null, EpisodeCode? last = null, int? stars = null) =>
        new(IdOf(n), "sam", "Sam", kind, Severance, "Severance", null, episodes, first, last, stars, DateTime.UtcNow.AddMinutes(-5.5));

    private IRenderedComponent<FeedView> Show() => Render<FeedView>();

    /// <summary>
    /// The feed with <paramref name="items"/> in it and no more behind them, once it is in.
    /// </summary>
    private IRenderedComponent<FeedView> Open(params FeedItem[] items)
    {
        Service.Get(MePath, Ann);
        Service.Get(FeedPath, new Feed(items, null));
        var cut = Show();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", Texts(cut, "p")));
        return cut;
    }

    /// <summary>
    /// The feed's first page, and <paramref name="older"/> for what is asked for before it.
    /// </summary>
    private void FeedIs(Feed first, Func<HttpResponseMessage> older) =>
        Service.On(HttpMethod.Get, FeedPath, asked => asked.Url.Query.Length == 0 ? Service.Json(first) : older());

    private static IElement Button(IRenderedComponent<FeedView> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    /// <summary>
    /// The line under the view's name: who the member follows and is followed by, and what wants their attention.
    /// </summary>
    private static string Counts(IRenderedComponent<FeedView> cut) => Text(cut.Find("p.muted.small"));

    private static List<string> Items(IRenderedComponent<FeedView> cut) => [.. cut.FindAll("ul.feed li").Select(Words)];

    [Fact]
    public void It_says_how_many_the_member_follows_and_is_followed_by_with_a_way_to_them()
    {
        var cut = Open();

        Assert.Equal("3 following · 2 followers", Counts(cut));
        Assert.Equal(["feed/people"], cut.FindAll("p.muted.small a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void One_follower_is_not_counted_as_several()
    {
        Service.Get(MePath, Ann with { Followers = 1, Following = 1 });
        Service.Get(FeedPath, new Feed([], null));

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal("1 following · 1 follower", Counts(cut)));
    }

    [Fact]
    public void Nobody_following_is_no_followers()
    {
        Service.Get(MePath, Ann with { Followers = 0, Following = 0 });
        Service.Get(FeedPath, new Feed([], null));

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal("0 following · 0 followers", Counts(cut)));
    }

    [Theory]
    [InlineData(1, "3 following · 2 followers · 1 follow request")]
    [InlineData(4, "3 following · 2 followers · 4 follow requests")]
    public void People_asking_to_follow_are_counted_with_a_way_to_answer_them(int requests, string says)
    {
        Service.Get(MePath, Ann with { Private = true, Requests = requests });
        Service.Get(FeedPath, new Feed([], null));

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(says, Counts(cut)));
        Assert.Equal(["feed/people", "feed/people"], cut.FindAll("p.muted.small a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_member_not_sharing_their_activity_is_told_so_with_a_way_to_settings()
    {
        Service.Get(MePath, Ann with { ShareActivity = false });
        Service.Get(FeedPath, new Feed([], null));

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal("3 following · 2 followers · you're not sharing your activity", Counts(cut)));
        Assert.Equal("settings", cut.FindAll("p.muted.small a")[^1].GetAttribute("href"));
    }

    [Fact]
    public void A_member_social_knows_nothing_of_has_the_feed_without_the_counts()
    {
        Service.Get(FeedPath, new Feed([Did("finished")], null));

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Single(Items(cut)));
        Assert.Empty(cut.FindAll("p.muted.small"));
    }

    [Fact]
    public void It_always_has_a_way_to_find_people()
    {
        var cut = Open();

        var link = cut.Find(".tool-links a");
        Assert.Equal("feed/people", link.GetAttribute("href"));
        Assert.Contains("Find people", Text(link), StringComparison.Ordinal);
        Assert.Contains("Follow friends to see what they watch and rate.", Text(link), StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_feed_says_how_it_fills()
    {
        var cut = Open();

        Assert.Equal(Empty, Text(cut.Find("p.notice")));
        Assert.Empty(cut.FindAll("ul.feed"));
        Assert.DoesNotContain("Older", Texts(cut, "button"));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_social_with_no_feed_for_the_member_shows_an_empty_one()
    {
        Service.Get(MePath, Ann);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(Empty, Text(cut.Find("p.notice"))));
    }

    [Fact]
    public void Each_item_says_who_did_what_to_which_show_and_when()
    {
        var cut = Open(
            Did("watched", 1, 1, new EpisodeCode(2, 3)),
            Did("finished", 2),
            Did("followed", 3),
            Did("rated", 4, stars: 4));

        Assert.Equal([
            "Sam watched Severance S02E03 · 5 min ago",
            "Sam finished Severance 5 min ago",
            "Sam started following Severance 5 min ago",
            "Sam rated Severance ★★★★☆ 5 min ago"], Items(cut));
        Assert.Equal("users/sam", cut.Find("ul.feed li a.strong").GetAttribute("href"));
        Assert.Equal($"shows/{Severance}", cut.FindAll("ul.feed li")[0].QuerySelectorAll(".feed-body a")[1].GetAttribute("href"));
    }

    [Fact]
    public void Episodes_watched_are_given_by_number_as_one_two_or_a_run()
    {
        var cut = Open(
            Did("watched", 1, 2, new EpisodeCode(2, 1), new EpisodeCode(2, 3)),
            Did("watched", 2, 4, new EpisodeCode(2, 1), new EpisodeCode(2, 4)),
            Did("watched", 3, 12),
            Did("watched", 4, 1));

        Assert.Equal([
            "Sam watched Severance S02E01 and S02E03 · 5 min ago",
            "Sam watched Severance S02E01–S02E04 · 4 episodes · 5 min ago",
            "Sam watched Severance 12 episodes · 5 min ago",
            "Sam watched Severance 1 episode · 5 min ago"], Items(cut));
    }

    [Fact]
    public void A_show_the_copy_has_no_title_for_is_a_show()
    {
        var cut = Open(Did("followed") with { ShowTitle = null });

        Assert.Equal(["Sam started following a show 5 min ago"], Items(cut));
    }

    [Fact]
    public void One_star_is_read_out_as_one_star()
    {
        var cut = Open(Did("rated", stars: 1));

        Assert.Equal("1 star", cut.Find(".feed-stars").GetAttribute("aria-label"));
    }

    [Fact]
    public void With_more_behind_the_first_page_older_asks_for_what_came_before_and_adds_it_below()
    {
        Service.Get(MePath, Ann);
        FeedIs(new Feed([Did("finished", 1)], Earlier), () => Service.Json(new Feed([Did("followed", 2)], null)));
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Single(Items(cut)));

        Button(cut, "Older").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Sam finished Severance 5 min ago", "Sam started following Severance 5 min ago"], Items(cut)));
        Assert.Equal(["", "before=2026-12-01T10:00:00.0000000Z"], Service.Queries(FeedPath).Select(Uri.UnescapeDataString));
        // That was the last of it.
        Assert.DoesNotContain("Older", Texts(cut, "button"));
    }

    [Fact]
    public void Older_stays_while_there_is_more_and_asks_from_where_the_last_page_ended()
    {
        var pages = 1;
        Service.Get(MePath, Ann);
        FeedIs(new Feed([Did("finished", 1)], Earlier), () => Service.Json(new Feed([Did("followed", ++pages)], Earlier.AddDays(-1))));
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Single(Items(cut)));

        Button(cut, "Older").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, Items(cut).Count));
        Button(cut, "Older").Click();

        cut.WaitForAssertion(() => Assert.Equal(3, Items(cut).Count));
        Assert.Equal("before=2026-11-30T10:00:00.0000000Z", Uri.UnescapeDataString(Service.Queries(FeedPath)[^1]));
        Assert.Contains("Older", Texts(cut, "button"));
    }

    [Fact]
    public void Older_that_fails_says_so_keeps_what_is_listed_and_can_be_asked_for_again()
    {
        var down = true;
        Service.Get(MePath, Ann);
        FeedIs(new Feed([Did("finished", 1)], Earlier),
            () => down ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Service.Json(new Feed([Did("followed", 2)], null)));
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Single(Items(cut)));

        Button(cut, "Older").Click();

        cut.WaitForAssertion(() => Assert.Equal([Failed], Alerts(cut)));
        Assert.Equal(["Sam finished Severance 5 min ago"], Items(cut));
        Assert.False(Button(cut, "Older").HasAttribute("disabled"));

        down = false;
        Button(cut, "Older").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, Items(cut).Count));
        // What failed has now worked: the notice goes.
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_feed_that_can_not_be_read_says_so_without_staying_as_loading()
    {
        Service.Get(MePath, Ann);
        Service.Fails(HttpMethod.Get, FeedPath);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal([Failed], Alerts(cut)));
        Assert.DoesNotContain("Loading…", Texts(cut, "p"));
        Assert.Empty(cut.FindAll("p.notice"));
    }

    [Fact]
    public void A_feed_that_could_not_be_read_is_read_when_asked_for_again()
    {
        Service.Get(MePath, Ann);
        Service.Fails(HttpMethod.Get, FeedPath);
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Single(Alerts(cut)));
        Service.Get(FeedPath, new Feed([Did("finished")], null));

        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Sam finished Severance 5 min ago"], Items(cut)));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Counts_that_can_not_be_read_are_said_as_the_feed_failing()
    {
        Service.Fails(HttpMethod.Get, MePath);
        Service.Get(FeedPath, new Feed([Did("finished")], null));

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal([Failed], Alerts(cut)));
        Assert.Empty(Items(cut));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection, or try again in a moment."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", Texts(cut, "p"));
    }

    [Fact]
    public void A_session_that_has_ended_says_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Get, MePath, HttpStatusCode.Unauthorized);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(["Your session has ended. Please sign in again."], Alerts(cut)));
    }
}
