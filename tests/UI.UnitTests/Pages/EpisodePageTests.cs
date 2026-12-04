using System.Net;
using System.Text.Json;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker;

namespace UI.UnitTests.Pages;

/// <summary>
/// The episode page: what anyone sees of an episode, and for a member marking it watched, rating it, reacting to it
/// and talking about it, with the comments kept back until they have watched it.
/// </summary>
public class EpisodePageTests : PageTests
{
    private static readonly Guid Friends = Guid.NewGuid(), Pilot = Guid.NewGuid();
    private static readonly Guid Mine = Guid.NewGuid(), Theirs = Guid.NewGuid();

    private static readonly string EpisodePath = $"catalog/api/v1/episodes/{Pilot}";
    private static readonly string ProgressPath = $"tracking/api/v1/progress/{Friends}";
    private static readonly string SummaryPath = $"ratings/api/v1/episodes/{Pilot}/ratings/summary";
    private static readonly string RatingPath = $"ratings/api/v1/episodes/{Pilot}/rating";
    private static readonly string ReactionsPath = $"ratings/api/v1/episodes/{Pilot}/reactions";
    private static readonly string ReactionPath = $"ratings/api/v1/episodes/{Pilot}/reaction";
    private static readonly string CommentsPath = $"ratings/api/v1/episodes/{Pilot}/comments";
    private const string WatchedPath = "tracking/api/v1/watched";

    /// <summary>
    /// Nobody has said anything yet, until a test says who did.
    /// </summary>
    public EpisodePageTests() => Comments();

    private static Comment Said(Guid id, string who, string? text, bool mine = false, bool spoiler = false, string? hidden = null) =>
        new(id, who, text, spoiler, mine, DateTime.UtcNow.AddHours(-1), hidden);

    /// <summary>
    /// The pilot of Friends in the catalog, aired a month ago or still a month away.
    /// </summary>
    private void InTheCatalog(bool aired = true)
    {
        Service.Get(EpisodePath, new Episode(Pilot, Friends, 1, 1, "The One Where Monica Gets a Roommate", "Rachel leaves her wedding.",
            DateTimeOffset.UtcNow.AddDays(aired ? -30 : 30), 22, EpisodeLabel.None));
        Service.Get($"catalog/api/v1/shows/{Friends}", new ShowDetail(Friends, "Friends", null, null, null, new DateOnly(1994, 9, 22), ShowStatus.Ended,
            "NBC", ["Comedy"], [new SeasonSummary(1, "Season 1", 1, null)], [], "US", [], null, null, null));
    }

    private void Watched(bool watched)
    {
        Guid[] ids = watched ? [Pilot] : [];
        Service.Get(ProgressPath, new ShowProgress(Friends, WatchStatus.Watching, 1, 1, ids.Length, ids.Length * 100.0, null, [new SeasonProgress(1, 1, 1, ids.Length)], ids));
    }

    private void Comments(params Comment[] comments) => Service.Get(CommentsPath, new CommentsPage(false, comments.Length, comments));

    /// <summary>
    /// A member's page of the pilot, opened once its comments are in.
    /// </summary>
    private IRenderedComponent<EpisodePage> OpenAsMember(bool watched = true)
    {
        InTheCatalog();
        SignIn();
        Watched(watched);
        var cut = Render<EpisodePage>(p => p.Add(page => page.Id, Pilot));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private IRenderedComponent<EpisodePage> Open()
    {
        var cut = Render<EpisodePage>(p => p.Add(page => page.Id, Pilot));
        cut.WaitForElement("h1");
        return cut;
    }

    [Fact]
    public void An_episode_that_isnt_in_the_catalog_says_so()
    {
        var cut = Render<EpisodePage>(p => p.Add(page => page.Id, Pilot));

        cut.WaitForAssertion(() => Assert.Contains("This episode isn't in the catalog.", cut.Markup));
    }

    [Fact]
    public void A_catalog_that_cant_be_reached_says_so_instead_of_that_the_episode_is_missing()
    {
        Service.Fails(HttpMethod.Get, EpisodePath);

        var cut = Render<EpisodePage>(p => p.Add(page => page.Id, Pilot));

        cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("isn't in the catalog", cut.Markup);
    }

    [Fact]
    public void Anyone_sees_the_episode_its_show_and_its_rating_and_is_asked_to_sign_in_for_the_rest()
    {
        InTheCatalog();
        Service.Get(SummaryPath, new RatingSummary(4.25, 12, [0, 0, 2, 5, 5]));

        var cut = Open();

        Assert.Equal("S01E01 · The One Where Monica Gets a Roommate", cut.Find("h1").TextContent);
        Assert.Equal($"shows/{Friends}", cut.Find("p > a").GetAttribute("href"));
        Assert.Contains("Friends", cut.Find("p > a").TextContent);
        Assert.Contains("Rachel leaves her wedding.", cut.Markup);
        cut.WaitForAssertion(() => Assert.Contains("★ 4.3 (12)", cut.Find(".rating-line").TextContent));
        Assert.Contains("Sign in to mark this episode watched", cut.Markup);
        Assert.Empty(cut.FindAll("input[type=checkbox]"));
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("GET tracking/", StringComparison.Ordinal) || c == $"GET {CommentsPath}");
    }

    [Fact]
    public void A_member_who_has_watched_it_sees_their_tick_their_stars_and_the_comments()
    {
        Service.Get(RatingPath, new MyRating(4, DateTime.UnixEpoch));
        Comments(Said(Theirs, "Bo", "What a start."));

        var cut = OpenAsMember();

        Assert.True(cut.Find(".actions input[type=checkbox]").HasAttribute("checked"));
        Assert.Contains("Watched", cut.Find(".actions label").TextContent);
        Assert.Equal(4, cut.FindAll(".actions .star.on").Count);
        Assert.Contains("What a start.", cut.Find("ul.comments").TextContent);
        Assert.Equal("reveal=true&includeSpoilers=false", Assert.Single(Service.Queries(CommentsPath)));
    }

    [Fact]
    public void An_episode_still_to_air_cant_be_marked_watched()
    {
        InTheCatalog(aired: false);
        SignIn();
        Watched(false);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.True(cut.Find(".actions input[type=checkbox]").HasAttribute("disabled")));
        Assert.Contains("Not aired yet", cut.Find(".actions label").TextContent);
    }

    [Fact]
    public void Comments_are_kept_back_from_a_member_who_hasnt_watched_it_until_they_ask()
    {
        Service.Get(CommentsPath, new CommentsPage(true, 2, []));
        var cut = OpenAsMember(watched: false);
        Assert.Contains("2 comment(s) hidden to avoid spoilers", cut.Markup);
        Assert.Empty(cut.FindAll("form.comment-form"));

        Comments(Said(Theirs, "Bo", "What a start."));
        cut.FindAll("button").Single(b => b.TextContent == "Show anyway").Click();

        cut.WaitForAssertion(() => Assert.Contains("What a start.", cut.Markup));
        Assert.Equal(["reveal=false&includeSpoilers=false", "reveal=true&includeSpoilers=false"], Service.Queries(CommentsPath));
    }

    [Fact]
    public void Comments_the_service_has_nothing_of_are_none_and_one_can_still_be_written()
    {
        Service.Fails(HttpMethod.Get, CommentsPath, HttpStatusCode.NotFound);

        var cut = OpenAsMember();

        Assert.NotEmpty(cut.FindAll("form.comment-form"));
        Assert.Empty(cut.FindAll("ul.comments > li"));
    }

    [Fact]
    public void Marking_it_watched_sends_the_episode_and_then_asks_for_its_comments_unhidden()
    {
        Service.Get(CommentsPath, new CommentsPage(true, 2, []));
        var cut = OpenAsMember(watched: false);

        cut.Find(".actions input[type=checkbox]").Change(true);

        cut.WaitForAssertion(() => Assert.Equal("reveal=true&includeSpoilers=false", Service.Queries(CommentsPath)[^1]));
        Assert.Contains(Pilot.ToString(), Assert.Single(Service.Sent(HttpMethod.Post, WatchedPath)));
        Assert.Contains("Watched", cut.Find(".actions label").TextContent);
    }

    [Fact]
    public void Taking_the_mark_away_asks_the_service_to()
    {
        var cut = OpenAsMember();

        cut.Find(".actions input[type=checkbox]").Change(false);

        cut.WaitForAssertion(() => Assert.Contains($"DELETE {WatchedPath}/{Pilot}", Service.Calls));
        Assert.Contains("Mark as watched", cut.Find(".actions label").TextContent);
    }

    [Fact]
    public void Stars_are_sent_with_the_show_and_the_rating_everyone_sees_is_read_again()
    {
        var cut = OpenAsMember();
        Service.On(HttpMethod.Put, RatingPath, _ =>
        {
            Service.Get(SummaryPath, new RatingSummary(5, 1, [0, 0, 0, 0, 1]));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.FindAll(".actions .star")[4].Click();

        cut.WaitForAssertion(() => Assert.Contains("★ 5.0 (1)", cut.Find(".rating-line").TextContent));
        var sent = Assert.Single(Service.Sent(HttpMethod.Put, RatingPath));
        Assert.Contains("\"stars\":5", sent);
        Assert.Contains(Friends.ToString(), sent);
    }

    [Fact]
    public void A_reaction_is_sent_and_choosing_ones_own_again_takes_it_back()
    {
        var cut = OpenAsMember();
        Service.On(HttpMethod.Put, ReactionPath, _ =>
        {
            Service.Get(ReactionsPath, new Reactions([new ReactionCount("🔥", 3)], "🔥"));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.FindAll(".reactions button").Single(b => b.TextContent.Contains("🔥", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("3", cut.Find(".reaction.mine span").TextContent));
        Assert.Equal("🔥", JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Put, ReactionPath))).RootElement.GetProperty("emoji").GetString());

        cut.Find(".reaction.mine").Click();

        cut.WaitForAssertion(() => Assert.Contains($"DELETE {ReactionPath}", Service.Calls));
    }

    [Fact]
    public void A_comment_is_posted_with_its_spoiler_mark_and_the_box_is_emptied()
    {
        var cut = OpenAsMember();
        Assert.True(cut.Find("form.comment-form button[type=submit]").HasAttribute("disabled"));
        Service.On(HttpMethod.Post, CommentsPath, _ =>
        {
            Comments(Said(Mine, "Ann", "She got off the plane.", mine: true, spoiler: true));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.Find("form.comment-form textarea").Input("She got off the plane.");
        cut.Find("form.comment-form input[type=checkbox]").Change(true);
        cut.Find("form.comment-form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("She got off the plane.", cut.Find("ul.comments").TextContent));
        var sent = Assert.Single(Service.Sent(HttpMethod.Post, CommentsPath));
        Assert.Contains("\"text\":\"She got off the plane.\"", sent);
        Assert.Contains("\"isSpoiler\":true", sent);
        Assert.Equal("", cut.Find("form.comment-form textarea").GetAttribute("value") ?? "");
    }

    [Fact]
    public void Spoilers_in_the_comments_are_hidden_until_asked_for()
    {
        Comments(Said(Theirs, "Bo", null, spoiler: true));
        var cut = OpenAsMember();
        Assert.Contains("Spoiler hidden", cut.Find("ul.comments").TextContent);

        Comments(Said(Theirs, "Bo", "They were on a break.", spoiler: true));
        cut.FindAll("button").Single(b => b.TextContent == "Show spoilers").Click();

        cut.WaitForAssertion(() => Assert.Contains("They were on a break.", cut.Find("ul.comments").TextContent));
        Assert.Equal("reveal=true&includeSpoilers=true", Service.Queries(CommentsPath)[^1]);
    }

    [Fact]
    public void Ones_own_comment_can_be_edited_or_deleted_and_someone_elses_only_flagged()
    {
        Comments(Said(Mine, "Ann", "Loved it.", mine: true), Said(Theirs, "Bo", "Me too."));
        var cut = OpenAsMember();
        var comments = cut.FindAll("ul.comments > li");
        Assert.Equal(["Edit", "Delete"], comments[0].QuerySelectorAll(".insight-meta button").Select(b => b.TextContent));
        Assert.Equal(["Flag"], comments[1].QuerySelectorAll(".insight-meta button").Select(b => b.TextContent));

        cut.FindAll("ul.comments button").Single(b => b.TextContent == "Edit").Click();
        cut.Find("form.comment-edit textarea").Input("Loved it, mostly.");
        cut.Find("form.comment-edit").Submit();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("form.comment-edit")));
        Assert.Contains("\"text\":\"Loved it, mostly.\"", Assert.Single(Service.Sent(HttpMethod.Put, $"ratings/api/v1/comments/{Mine}")));

        cut.FindAll("ul.comments button").Single(b => b.TextContent == "Delete").Click();

        cut.WaitForAssertion(() => Assert.Contains($"DELETE ratings/api/v1/comments/{Mine}", Service.Calls));
    }

    [Fact]
    public void A_comment_a_moderator_hid_says_so_and_cant_be_edited()
    {
        Comments(Said(Mine, "Ann", "Loved it.", mine: true, hidden: "moderator"));

        var cut = OpenAsMember();

        Assert.Equal(["Delete"], cut.FindAll("ul.comments .insight-meta button").Select(b => b.TextContent));
        Assert.NotEmpty(cut.FindAll("ul.comments .insight-meta .tag"));
    }

    [Fact]
    public void On_the_phone_without_a_connection_an_episode_opened_before_shows_what_was_saved_and_what_was_done_since()
    {
        OnThePhone();
        Service.Get(SummaryPath, new RatingSummary(4.25, 12, [0, 0, 2, 5, 5]));
        Service.Get(RatingPath, new MyRating(3, DateTime.UnixEpoch));
        Service.Get(ReactionsPath, new Reactions([new ReactionCount("🔥", 2)], null));
        OpenAsMember().Dispose();

        Service.Unreachable = true;
        var cut = Render<EpisodePage>(p => p.Add(page => page.Id, Pilot));
        cut.WaitForAssertion(() => Assert.Contains("The comments couldn't be read just now.", cut.Markup));

        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.True(cut.Find(".actions input[type=checkbox]").HasAttribute("checked"));
        Assert.Equal(3, cut.FindAll(".actions .star.on").Count);
        Assert.Contains("★ 4.3 (12)", cut.Find(".rating-line").TextContent);

        cut.FindAll(".actions .star")[4].Click();
        cut.FindAll(".reactions button").Single(b => b.TextContent.Contains("🔥", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("3", cut.Find(".reaction.mine span").TextContent));
        Assert.Equal(5, cut.FindAll(".actions .star.on").Count);
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Connection.Pending);
    }

    [Fact]
    public void Comments_that_cant_be_read_say_so_where_they_would_be_and_can_be_tried_again()
    {
        Service.Fails(HttpMethod.Get, CommentsPath);
        InTheCatalog();
        SignIn();
        Watched(true);
        var cut = Render<EpisodePage>(p => p.Add(page => page.Id, Pilot));
        cut.WaitForAssertion(() => Assert.Contains("The comments couldn't be read just now.", cut.Markup));

        Comments(Said(Theirs, "Bo", "What a start."));
        cut.FindAll("button").Single(b => b.TextContent == "Try again").Click();

        cut.WaitForAssertion(() => Assert.Contains("What a start.", cut.Markup));
    }

    [Fact]
    public void A_change_the_service_refuses_is_said()
    {
        var cut = OpenAsMember();
        Service.Fails(HttpMethod.Put, RatingPath);

        cut.FindAll(".actions .star")[2].Click();

        cut.WaitForElement("[role=alert]");
    }

    [Fact]
    public void With_the_spoiler_shield_on_the_title_and_summary_are_hidden_until_it_is_watched()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        Device.Preferences["spoiler-shield"] = "on";
        Service.On(HttpMethod.Post, WatchedPath, _ =>
        {
            Watched(true);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = OpenAsMember(watched: false);
        Assert.DoesNotContain("Monica", cut.Markup);
        Assert.DoesNotContain("Rachel leaves her wedding.", cut.Markup);
        Assert.Equal(2, cut.FindAll("button.spoiler-hidden").Count);

        cut.Find(".actions input[type=checkbox]").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("Monica", cut.Find("h1").TextContent));
        Assert.Contains("Rachel leaves her wedding.", cut.Markup);
    }
}
