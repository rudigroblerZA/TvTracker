using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Someone's page on Feed: who they are, whether the member follows them, the shows the two have in common, the
/// lists they share and what they have been watching — as much of it as the member may see.
/// </summary>
public partial class UserPageTests : PageTests
{
    private const string Path = "social/api/v1/people/sam", Shared = "social/api/v1/people/sam/together", Follow = "social/api/v1/people/sam/follow",
        Block = "social/api/v1/people/sam/block";

    private static readonly Guid Severance = Guid.NewGuid(), Andor = Guid.NewGuid();

    private static readonly SocialPerson Sam = new("sam", "Sam", 12, 3, IsFollowing: false, FollowsYou: false, IsYou: false);

    private static SocialPersonPage Of(SocialPerson? person = null, bool shares = true, bool canSee = true, IReadOnlyList<SharedListSummary>? lists = null,
        params FeedItem[] activity) => new(person ?? Sam, shares, activity, canSee, lists);

    // Two hours and a bit ago, so it reads "2 h ago" however long the test takes.
    private static FeedItem Did(string kind, string? show = "Severance", int episodes = 0, EpisodeCode? first = null, EpisodeCode? last = null, int? stars = null) =>
        new(Guid.NewGuid(), "sam", "Sam", kind, Severance, show, null, episodes, first, last, stars, DateTime.UtcNow.AddMinutes(-125));

    private static PeerProgress At(int season, int episode, int watched, int aired) => new(watched, aired, new EpisodeCode(season, episode), false);

    private static readonly PeerProgress NotStarted = new(0, 10, null, false), Done = new(10, 10, new EpisodeCode(1, 10), true);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>
    /// What is read of an element: its pieces of text a space apart, without the initials a picture stands in with.
    /// </summary>
    private static string Text(IElement element) => string.Join(' ', element.Descendants<IText>()
        .Where(t => t.ParentElement!.Closest("[aria-hidden=true], .poster") is null)
        .Select(t => Spaces().Replace(t.Data, " ").Trim())
        .Where(t => t.Length > 0));

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// Sam's page, opened by a member once it is in, has failed or has been found empty.
    /// </summary>
    private IRenderedComponent<UserPage> Open(SocialPersonPage? page = null, Together? together = null)
    {
        SignIn();
        if (page is not null)
        {
            Service.Get(Path, page);
        }
        if (together is not null)
        {
            Service.Get(Shared, together);
        }
        var cut = Render<UserPage>(p => p.Add(x => x.UserId, "sam"));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static IElement? Button(IRenderedComponent<UserPage> cut, string text) => cut.FindAll("button").FirstOrDefault(b => Text(b) == text);

    private static string Header(IRenderedComponent<UserPage> cut) => Text(cut.Find(".user-hero p"));

    private static List<string> Activity(IRenderedComponent<UserPage> cut) => [.. cut.FindAll(".feed-item .feed-body").Select(Text)];

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_nobody()
    {
        Service.Get(Path, Of(activity: Did("finished")));

        var cut = Render<UserPage>(p => p.Add(x => x.UserId, "sam"));

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see people's activity.", cut.Markup));
        Assert.DoesNotContain("Sam", cut.Markup);
        Assert.Empty(cut.FindAll(".feed-item"));
    }

    [Fact]
    public void Someone_who_isnt_there_is_said_not_to_be()
    {
        var cut = Open();

        Assert.Contains("There's nobody here.", cut.Markup);
        Assert.Empty(cut.FindAll("h1"));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.DoesNotContain($"GET {Shared}", Service.Calls);
    }

    [Fact]
    public void The_header_names_them_and_counts_their_followers_and_who_they_follow()
    {
        var cut = Open(Of());

        Assert.Equal("Sam", cut.Find("h1").TextContent);
        Assert.Equal("12 followers · 3 following", Header(cut));
    }

    [Fact]
    public void One_follower_is_not_followers_and_a_private_profile_that_follows_the_member_is_tagged_both_ways()
    {
        var cut = Open(Of(Sam with { Followers = 1, Following = 0, Private = true, FollowsYou = true, IsFollowing = true }));

        Assert.Equal("1 follower · 0 following Private Follows you", Header(cut));
        Assert.Equal(["Private", "Follows you"], cut.FindAll(".user-hero .tag").Select(t => t.TextContent));
    }

    [Fact]
    public void A_private_profile_the_member_doesnt_follow_shows_no_counts_or_activity_and_says_how_to_see_them()
    {
        var cut = Open(Of(Sam with { Private = true }, shares: false, canSee: false, lists: [new SharedListSummary(Guid.NewGuid(), "Weekend", null, 2, DateTime.UtcNow)],
            activity: Did("finished")));

        Assert.Equal("Private", Header(cut));
        Assert.Equal("Sam's profile is private. Request to follow to see what they watch and their lists.", Text(cut.Find(".notice")));
        Assert.Equal("Request to follow", Text(cut.Find(".user-hero button")));
        Assert.Empty(cut.FindAll("h2"));
        Assert.Empty(cut.FindAll(".feed-item"));
        Assert.DoesNotContain("Weekend", cut.Markup);
        Assert.DoesNotContain($"GET {Shared}", Service.Calls);
    }

    [Fact]
    public void A_private_profile_the_member_has_asked_to_follow_says_the_request_is_waiting()
    {
        var cut = Open(Of(Sam with { Private = true, Requested = true }, shares: false, canSee: false));

        Assert.Equal("Sam's profile is private. Your request is waiting for their approval.", Text(cut.Find(".notice")));
        var button = cut.Find(".user-hero button");
        Assert.Equal("Requested", Text(button));
        Assert.Equal("Withdraw request to follow Sam", button.GetAttribute("aria-label"));
    }

    [Fact]
    public void The_members_own_page_has_nothing_to_follow_or_block_and_no_shows_in_common()
    {
        var cut = Open(Of(Sam with { IsYou = true }, activity: Did("finished")),
            new Together(Sam, [new TogetherShow(Severance, "Severance", null, NotStarted, NotStarted, null)]));

        Assert.Equal("Sam", cut.Find("h1").TextContent);
        Assert.Empty(cut.FindAll("button"));
        Assert.DoesNotContain("Watching together", cut.Markup);
        Assert.DoesNotContain($"GET {Shared}", Service.Calls);
        Assert.Single(cut.FindAll(".feed-item"));
    }

    [Fact]
    public void Following_someone_asks_the_service_and_the_button_says_so()
    {
        Service.On(HttpMethod.Post, Follow, _ => Service.Json(new FollowState(true, false)));
        var cut = Open(Of());
        var button = cut.Find(".user-hero button");
        Assert.Equal("Follow", Text(button));
        Assert.Equal("Follow Sam", button.GetAttribute("aria-label"));

        button.Click();

        cut.WaitForAssertion(() => Assert.Equal("Following", Text(cut.Find(".user-hero button"))));
        Assert.Equal("Unfollow Sam", cut.Find(".user-hero button").GetAttribute("aria-label"));
        Assert.Contains($"POST {Follow}", Service.Calls);
    }

    [Fact]
    public void Unfollowing_someone_asks_the_service_and_the_button_offers_to_follow_again()
    {
        var cut = Open(Of(Sam with { IsFollowing = true }));
        Assert.Equal("Following", Text(cut.Find(".user-hero button")));

        cut.Find(".user-hero button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Follow", Text(cut.Find(".user-hero button"))));
        Assert.Contains($"DELETE {Follow}", Service.Calls);
    }

    [Fact]
    public void A_follow_that_fails_leaves_the_button_as_it_was()
    {
        Service.Fails(HttpMethod.Post, Follow);
        var cut = Open(Of());

        cut.Find(".user-hero button").Click();

        cut.WaitForAssertion(() => Assert.Contains($"POST {Follow}", Service.Calls));
        cut.WaitForAssertion(() => Assert.False(cut.Find(".user-hero button").HasAttribute("disabled")));
        Assert.Equal("Follow", Text(cut.Find(".user-hero button")));
    }

    [Fact(Skip = "BUG: after asking to follow a private profile the page still says to request to follow, beside a button that says Requested")]
    public void Asking_to_follow_a_private_profile_says_the_request_is_waiting()
    {
        Service.On(HttpMethod.Post, Follow, _ => Service.Json(new FollowState(false, true)));
        var cut = Open(Of(Sam with { Private = true }, shares: false, canSee: false));

        cut.Find(".user-hero button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Requested", Text(cut.Find(".user-hero button"))));
        cut.WaitForAssertion(() => Assert.Equal("Sam's profile is private. Your request is waiting for their approval.", Text(cut.Find(".notice"))));
    }

    [Fact(Skip = "BUG: following someone leaves their follower count as it was, beside a button that says Following")]
    public void Following_someone_counts_the_member_among_their_followers()
    {
        Service.On(HttpMethod.Post, Follow, _ => Service.Json(new FollowState(true, false)));
        var cut = Open(Of());
        // What the service says of Sam once the member follows them.
        Service.Get(Path, Of(Sam with { Followers = 13, IsFollowing = true }));

        cut.Find(".user-hero button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Following", Text(cut.Find(".user-hero button"))));
        cut.WaitForAssertion(() => Assert.Equal("13 followers · 3 following", Header(cut)));
    }

    [Fact]
    public void Blocking_asks_first_and_cancelling_blocks_nobody()
    {
        var cut = Open(Of());

        Button(cut, "Block")!.Click();

        Assert.Contains("Block Sam? Neither of you will see the other, and any follows between you end.", Text(Button(cut, "Cancel")!.ParentElement!));
        Button(cut, "Cancel")!.Click();
        Assert.DoesNotContain("Block Sam?", cut.Markup);
        Assert.NotNull(Button(cut, "Block"));
        Assert.DoesNotContain($"POST {Block}", Service.Calls);
    }

    [Fact]
    public void Blocking_once_confirmed_blocks_them_and_goes_to_the_members_people()
    {
        var cut = Open(Of());
        Button(cut, "Block")!.Click();

        cut.Find("button.btn-danger").Click();

        cut.WaitForAssertion(() => Assert.Equal("feed/people", Address.ToBaseRelativePath(Address.Uri)));
        Assert.Contains($"POST {Block}", Service.Calls);
    }

    [Fact]
    public void A_block_that_fails_says_so_and_goes_nowhere()
    {
        Service.Fails(HttpMethod.Post, Block);
        var cut = Open(Of());
        Button(cut, "Block")!.Click();

        cut.Find("button.btn-danger").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal("", Address.ToBaseRelativePath(Address.Uri));
        Assert.Equal("Sam", cut.Find("h1").TextContent);
    }

    [Fact]
    public void Shows_in_common_say_where_each_of_the_two_is_and_who_is_ahead()
    {
        var cut = Open(Of(), new Together(Sam,
        [
            new TogetherShow(Severance, "Severance", null, At(1, 4, 4, 19), At(2, 3, 12, 19), "them"),
            new TogetherShow(Andor, "Andor", null, Done, NotStarted, "you"),
            new TogetherShow(Guid.NewGuid(), "Slow Horses", null, At(1, 2, 2, 6), At(1, 2, 2, 6), "level"),
            // Neither has started it, and the catalog copy has no title for it yet.
            new TogetherShow(Guid.NewGuid(), null, null, NotStarted, NotStarted, null)
        ]));

        var rows = cut.FindAll(".together .person-row");
        Assert.Equal(["Severance You: Up to S01E04 · 4 of 19 Sam: Up to S02E03 · 12 of 19 Sam is ahead", "Andor You: Finished Sam: Following, not started You're ahead",
            "Slow Horses You: Up to S01E02 · 2 of 6 Sam: Up to S01E02 · 2 of 6 Level", "A show You: Following, not started Sam: Following, not started"], rows.Select(Text));
        Assert.All(rows[0].QuerySelectorAll("a"), a => Assert.Equal($"shows/{Severance}", a.GetAttribute("href")));
        Assert.Empty(rows[3].QuerySelectorAll(".tag"));
    }

    [Fact]
    public void With_no_shows_in_common_or_none_to_be_seen_there_is_no_such_section()
    {
        var cut = Open(Of(), new Together(Sam, []));

        Assert.DoesNotContain("Watching together", cut.Markup);
        Assert.Contains($"GET {Shared}", Service.Calls);
    }

    [Fact]
    public void Someone_who_doesnt_share_what_they_watch_is_said_so_and_isnt_asked_for_shows_in_common()
    {
        var cut = Open(Of(shares: false, activity: Did("finished")), new Together(Sam, [new TogetherShow(Severance, "Severance", null, NotStarted, NotStarted, null)]));

        Assert.Contains("Sam doesn't share what they watch.", cut.Markup);
        Assert.Empty(cut.FindAll(".feed-item"));
        Assert.DoesNotContain("Watching together", cut.Markup);
        Assert.DoesNotContain($"GET {Shared}", Service.Calls);
    }

    [Fact]
    public void An_evening_together_is_offered_only_with_both_of_its_flags_on()
    {
        FlagsOn.Add(FeatureFlags.TonightPlan);
        var together = new Together(Sam, [new TogetherShow(Severance, "Severance", null, NotStarted, NotStarted, null)]);

        var cut = Open(Of(), together);

        Assert.Contains("Shows you both follow or have started.", Text(cut.Find(".together p")));
        Assert.Empty(cut.FindAll(".together p a"));
    }

    [Fact]
    public void An_evening_together_links_to_tonight_with_them()
    {
        FlagsOn.UnionWith([FeatureFlags.TonightPlan, FeatureFlags.TonightTogether]);

        var cut = Open(Of(), new Together(Sam, [new TogetherShow(Severance, "Severance", null, NotStarted, NotStarted, null)]));

        var link = cut.WaitForElement(".together p a");
        Assert.Equal("Plan tonight with Sam", Text(link));
        Assert.Equal("tonight?with=sam", link.GetAttribute("href"));
    }

    [Fact]
    public void Their_shared_lists_are_linked_each_with_how_many_shows_and_what_it_is_for()
    {
        Guid weekend = Guid.NewGuid(), one = Guid.NewGuid(), none = Guid.NewGuid();

        var cut = Open(Of(lists: [new SharedListSummary(weekend, "Weekend", "For slow Sundays", 4, DateTime.UtcNow),
            new SharedListSummary(one, "The one", "", 1, DateTime.UtcNow), new SharedListSummary(none, "Soon", null, 0, DateTime.UtcNow)]));

        Assert.Contains("Lists", cut.FindAll("h2").Select(Text));
        var lists = cut.FindAll("section:not(.together):not(.user-hero) .person-row");
        Assert.Equal(["Weekend 4 shows · For slow Sundays", "The one 1 show", "Soon 0 shows"], lists.Select(Text));
        Assert.Equal([$"users/sam/lists/{weekend}", $"users/sam/lists/{one}", $"users/sam/lists/{none}"], lists.Select(l => l.QuerySelector("a")!.GetAttribute("href")));
    }

    [Fact]
    public void Someone_with_no_shared_lists_and_nothing_done_yet_has_no_lists_and_an_empty_activity()
    {
        var cut = Open(Of(lists: []));

        Assert.Equal(["Activity"], cut.FindAll("h2").Select(Text));
        Assert.Contains("Nothing yet.", cut.Markup);
        Assert.Empty(cut.FindAll(".feed-item"));
    }

    [Fact]
    public void Activity_says_what_they_did_to_which_show_and_when_without_their_name_before_each_line()
    {
        var cut = Open(Of(activity: [Did("finished"), Did("followed", "Andor"), Did("rated", stars: 4), Did("watched", null, episodes: 1, first: new EpisodeCode(2, 3))]));

        Assert.Equal(["Finished Severance 2 h ago", "Started following Andor 2 h ago", "Rated Severance ★★★★☆ 2 h ago", "Watched a show S02E03 · 2 h ago"], Activity(cut));
        Assert.All(cut.FindAll(".feed-item a:not(.avatar)"), a => Assert.Equal($"shows/{Severance}", a.GetAttribute("href")));
        Assert.Equal("4 stars", cut.Find(".feed-stars").GetAttribute("aria-label"));
    }

    [Fact]
    public void Watched_episodes_are_given_by_number_as_one_two_a_run_or_a_count_when_the_numbers_arent_known()
    {
        var cut = Open(Of(activity: [Did("watched", episodes: 2, first: new EpisodeCode(2, 1), last: new EpisodeCode(2, 3)),
            Did("watched", episodes: 4, first: new EpisodeCode(2, 1), last: new EpisodeCode(2, 4)), Did("watched", episodes: 12), Did("watched", episodes: 1),
            // Five watched, one of them known to the catalog copy.
            Did("watched", episodes: 5, first: new EpisodeCode(1, 1))]));

        Assert.Equal(["Watched Severance S02E01 and S02E03 · 2 h ago", "Watched Severance S02E01–S02E04 · 4 episodes · 2 h ago", "Watched Severance 12 episodes · 2 h ago",
            "Watched Severance 1 episode · 2 h ago", "Watched Severance 5 episodes · 2 h ago"], Activity(cut));
    }

    [Fact(Skip = "BUG: a one-star rating is read out as \"1 stars\"")]
    public void One_star_is_read_out_as_one_star()
    {
        var cut = Open(Of(activity: Did("rated", stars: 1)));

        Assert.Equal(["Rated Severance ★☆☆☆☆ 2 h ago"], Activity(cut));
        Assert.Equal("1 star", cut.Find(".feed-stars").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_page_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("h1"));
        Assert.DoesNotContain("There's nobody here.", cut.Markup);

        Service.Get(Path, Of(activity: Did("finished")));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Sam", cut.Find("h1").TextContent));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Single(cut.FindAll(".feed-item"));
    }

    [Fact]
    public void Shows_in_common_that_cant_be_read_say_so_beside_the_rest_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Shared);
        var cut = Open(Of(activity: Did("finished")));
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Equal("Sam", cut.Find("h1").TextContent);
        Assert.Single(cut.FindAll(".feed-item"));

        Service.Get(Shared, new Together(Sam, [new TogetherShow(Severance, "Severance", null, NotStarted, NotStarted, null)]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".together");
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Going_from_one_persons_page_to_anothers_reads_the_other()
    {
        var cut = Open(Of(activity: Did("finished")));
        Service.Get("social/api/v1/people/kim", Of(new SocialPerson("kim", "Kim", 0, 0, false, false, false), shares: false));

        cut.Render(p => p.Add(x => x.UserId, "kim"));

        cut.WaitForAssertion(() => Assert.Equal("Kim", cut.Find("h1").TextContent));
        Assert.Contains("Kim doesn't share what they watch.", cut.Markup);
        Assert.Empty(cut.FindAll(".feed-item"));
    }
}
