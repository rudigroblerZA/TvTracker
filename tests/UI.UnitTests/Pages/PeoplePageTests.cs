using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The member's people: who they follow and who follows them, the requests waiting on them, who they have blocked,
/// and a search for others by name.
/// </summary>
public class PeoplePageTests : PageTests
{
    private const string Me = "social/api/v1/me/social", Following = "social/api/v1/people/ann/following", Followers = "social/api/v1/people/ann/followers",
        Requests = "social/api/v1/me/follow-requests", Blocks = "social/api/v1/me/blocks", Search = "social/api/v1/people";

    private static readonly SocialPerson Sam = Person("sam", "Sam"), Kim = Person("kim", "Kim"), Lee = Person("lee", "Lee");

    private static SocialPerson Person(string id, string name, int followers = 0, int following = 0) => new(id, name, followers, following, false, false, false);

    private static MySocial Ann(int requests = 0) => new("ann", "Ann", true, 0, 0, false, requests);

    /// <summary>
    /// The page, opened by Ann once her people are in or have failed. What a test doesn't give is nobody.
    /// </summary>
    private IRenderedComponent<PeoplePage> Open(IReadOnlyList<SocialPerson>? following = null, IReadOnlyList<SocialPerson>? followers = null,
        IReadOnlyList<SocialPerson>? requests = null, IReadOnlyList<SocialPerson>? blocked = null)
    {
        SignIn();
        Service.Get(Me, Ann(requests?.Count ?? 0));
        Service.Get(Following, following ?? []);
        Service.Get(Followers, followers ?? []);
        Service.Get(Requests, requests ?? []);
        Service.Get(Blocks, blocked ?? []);
        var cut = Render<PeoplePage>();
        cut.WaitForAssertion(() => Assert.Equal(2, Section(cut, "Following").Children.Length + Section(cut, "Followers").Children.Length - 2));
        return cut;
    }

    /// <summary>
    /// The section under a heading that starts with <paramref name="heading"/> (a count follows it).
    /// </summary>
    private static IElement Section(IRenderedComponent<PeoplePage> cut, string heading) =>
        cut.FindAll("section").Single(s => Words(s.QuerySelector("h2")!).StartsWith(heading, StringComparison.Ordinal));

    private static List<string> Headings(IRenderedComponent<PeoplePage> cut) => [.. cut.FindAll("h2").Select(Words)];

    private static List<string> Rows(IElement section) => [.. section.QuerySelectorAll(".person-row").Select(Words)];

    private static void SearchFor(IRenderedComponent<PeoplePage> cut, string name)
    {
        cut.Find("#people-search").Change(name);
        cut.Find("form").Submit();
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_given_no_search()
    {
        var cut = Render<PeoplePage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to find and follow people.", cut.Markup));
        Assert.Empty(cut.FindAll("form"));
        Assert.Empty(cut.FindAll("h2"));
        Assert.Equal("shows?view=feed", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void The_people_the_member_follows_and_their_followers_are_listed_and_counted()
    {
        var cut = Open(following: [Sam with { Followers = 1, Following = 2, IsFollowing = true, FollowsYou = true }, Kim with { Followers = 5, IsFollowing = true }],
            followers: [Sam with { Followers = 1, Following = 2, IsFollowing = true, FollowsYou = true }]);

        Assert.Equal(["Following 2", "Followers 1"], Headings(cut));
        Assert.Equal(["Sam 1 follower · 2 following Follows you Following", "Kim 5 followers · 0 following Following"], Rows(Section(cut, "Following")));
        Assert.Equal(["Sam 1 follower · 2 following Follows you Following"], Rows(Section(cut, "Followers")));
        Assert.Equal(["users/sam", "users/kim"], Section(cut, "Following").QuerySelectorAll("a.strong").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_member_with_nobody_yet_is_told_so_and_shown_no_requests_or_blocks()
    {
        var cut = Open();

        Assert.Equal(["Following 0", "Followers 0"], Headings(cut));
        Assert.Equal("Following 0 You don't follow anyone yet. Search for friends above.", Words(Section(cut, "Following")));
        Assert.Equal("Followers 0 No followers yet.", Words(Section(cut, "Followers")));
        // Nobody waiting, so the requests aren't asked for.
        Assert.DoesNotContain($"GET {Requests}", Service.Calls);
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Requests_to_follow_are_listed_with_their_count_each_to_approve_or_decline_by_name()
    {
        var cut = Open(requests: [Sam, Kim]);

        var requests = Section(cut, "Follow requests");
        Assert.Equal("Follow requests 2", Words(requests.QuerySelector("h2")!));
        Assert.Equal(["Sam Approve Decline", "Kim Approve Decline"], Rows(requests));
        Assert.Equal(["Approve Sam", "Decline Sam", "Approve Kim", "Decline Kim"], requests.QuerySelectorAll("button").Select(b => b.GetAttribute("aria-label")));
        Assert.Equal("users/sam", requests.QuerySelector("a.strong")!.GetAttribute("href"));
        // Above the people already there, which is where it is looked for.
        Assert.Equal("Follow requests 2", Headings(cut)[0]);
    }

    [Fact]
    public void Approving_a_request_tells_the_service_and_the_person_moves_to_the_followers()
    {
        var cut = Open(requests: [Sam]);
        Service.Get(Me, Ann());
        Service.Get(Followers, new[] { Sam });

        cut.Find("button[aria-label='Approve Sam']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Following 0", "Followers 1"], Headings(cut)));
        Assert.Contains($"POST {Requests}/sam/approve", Service.Calls);
        Assert.Equal(["Sam 0 followers · 0 following Follow"], Rows(Section(cut, "Followers")));
    }

    [Fact]
    public void Declining_a_request_tells_the_service_and_the_request_goes_while_the_others_stay()
    {
        var cut = Open(requests: [Sam, Kim]);
        Service.Get(Me, Ann(1));
        Service.Get(Requests, new[] { Kim });

        cut.Find("button[aria-label='Decline Sam']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Kim Approve Decline"], Rows(Section(cut, "Follow requests"))));
        Assert.Contains($"DELETE {Requests}/sam", Service.Calls);
        Assert.DoesNotContain($"POST {Requests}/sam/approve", Service.Calls);
        Assert.Equal(["Follow requests 1", "Following 0", "Followers 0"], Headings(cut));
    }

    [Fact]
    public void A_request_that_cant_be_approved_stays_and_the_page_says_so()
    {
        Service.Fails(HttpMethod.Post, $"{Requests}/sam/approve");
        var cut = Open(requests: [Sam]);

        cut.Find("button[aria-label='Approve Sam']").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal(["Sam Approve Decline"], Rows(Section(cut, "Follow requests")));
    }

    [Fact]
    public void People_the_member_blocked_are_listed_without_a_link_and_unblocking_takes_one_off()
    {
        var cut = Open(blocked: [Sam, Kim]);
        var blocked = cut.WaitForElement("section:last-of-type");
        Assert.Equal("Blocked 2", Words(blocked.QuerySelector("h2")!));
        Assert.Equal(["Sam Unblock", "Kim Unblock"], Rows(blocked));
        Assert.Empty(blocked.QuerySelectorAll("a"));
        Service.Get(Blocks, new[] { Kim });

        cut.Find("button[aria-label='Unblock Sam']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Kim Unblock"], Rows(Section(cut, "Blocked"))));
        Assert.Contains("DELETE social/api/v1/people/sam/block", Service.Calls);
    }

    [Fact]
    public void Unblocking_the_last_one_takes_the_section_away()
    {
        var cut = Open(blocked: [Sam]);
        cut.WaitForElement("button[aria-label='Unblock Sam']");
        Service.Get(Blocks, Array.Empty<SocialPerson>());

        cut.Find("button[aria-label='Unblock Sam']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Following 0", "Followers 0"], Headings(cut)));
    }

    [Fact]
    public void A_search_asks_for_the_name_without_the_spaces_around_it_and_lists_who_it_finds()
    {
        Service.Get(Search, new[] { Sam with { Followers = 3, Private = true }, Lee with { IsFollowing = true } });
        var cut = Open();
        Assert.DoesNotContain("Results", Headings(cut));

        SearchFor(cut, "  sam lee ");

        cut.WaitForAssertion(() => Assert.Equal(["Results", "Following 0", "Followers 0"], Headings(cut)));
        Assert.Equal(["q=sam%20lee"], Service.Queries(Search));
        Assert.Equal(["Sam 3 followers · 0 following Request to follow", "Lee 0 followers · 0 following Following"], Rows(Section(cut, "Results")));
    }

    [Fact]
    public void A_search_that_finds_nobody_says_so()
    {
        var cut = Open();

        SearchFor(cut, "zed");

        cut.WaitForAssertion(() => Assert.Equal("Results Nobody by that name.", Words(Section(cut, "Results"))));
    }

    [Fact]
    public void A_search_for_less_than_two_letters_asks_nothing_and_clears_what_was_found_before()
    {
        Service.Get(Search, new[] { Sam });
        var cut = Open();
        SearchFor(cut, "sam");
        cut.WaitForAssertion(() => Assert.Contains("Results", Headings(cut)));

        SearchFor(cut, " s ");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Results", Headings(cut)));
        Assert.Single(Service.Queries(Search));
    }

    [Fact]
    public void A_search_that_fails_says_so_and_keeps_the_members_people_in_view()
    {
        Service.Fails(HttpMethod.Get, Search);
        var cut = Open(following: [Kim with { IsFollowing = true }]);

        SearchFor(cut, "sam");

        cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("Results", Headings(cut));
        Assert.Equal(["Kim 0 followers · 0 following Following"], Rows(Section(cut, "Following")));
    }

    [Fact]
    public void Trying_again_after_a_search_that_failed_searches_again()
    {
        Service.Fails(HttpMethod.Get, Search);
        var cut = Open();
        SearchFor(cut, "sam");
        var alert = cut.WaitForElement("[role=alert]");

        Service.Get(Search, new[] { Sam });
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=alert]")));
        cut.WaitForAssertion(() => Assert.Equal(["Sam 0 followers · 0 following Follow"], Rows(Section(cut, "Results"))));
    }

    [Fact]
    public void Following_someone_from_a_row_asks_the_service_and_the_button_says_so()
    {
        Service.On(HttpMethod.Post, "social/api/v1/people/sam/follow", _ => Service.Json(new FollowState(true, false)));
        var cut = Open(followers: [Sam]);
        var button = Section(cut, "Followers").QuerySelector("button")!;
        Assert.Equal("Follow Sam", button.GetAttribute("aria-label"));

        cut.Find("button[aria-label='Follow Sam']").Click();

        var following = cut.WaitForElement("button[aria-label='Unfollow Sam']");
        Assert.Equal("Following", Words(following));
        Assert.Contains("POST social/api/v1/people/sam/follow", Service.Calls);
    }

    [Fact]
    public void Following_a_private_profile_from_a_row_sends_a_request_which_selecting_it_again_withdraws()
    {
        Service.On(HttpMethod.Post, "social/api/v1/people/sam/follow", _ => Service.Json(new FollowState(false, true)));
        var cut = Open(followers: [Sam with { Private = true }]);
        Assert.Equal("Request to follow", Words(cut.Find("button[aria-label='Follow Sam']")));

        cut.Find("button[aria-label='Follow Sam']").Click();

        var requested = cut.WaitForElement("button[aria-label='Withdraw request to follow Sam']");
        Assert.Equal("Requested", Words(requested));

        requested.Click();

        cut.WaitForElement("button[aria-label='Follow Sam']");
        Assert.Contains("DELETE social/api/v1/people/sam/follow", Service.Calls);
    }

    [Fact]
    public void The_member_has_no_button_to_follow_themselves_or_someone_they_blocked()
    {
        Service.Get(Search, new[] { new SocialPerson("ann", "Ann", 0, 0, false, false, IsYou: true), Sam with { BlockedByYou = true } });
        var cut = Open();

        SearchFor(cut, "an");

        cut.WaitForAssertion(() => Assert.Equal(["Ann 0 followers · 0 following", "Sam 0 followers · 0 following"], Rows(Section(cut, "Results"))));
    }

    [Fact]
    public void People_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Me);
        var cut = Render<PeoplePage>();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("You don't follow anyone yet.", cut.Markup);
        Assert.DoesNotContain("No followers yet.", cut.Markup);

        Service.Get(Me, Ann());
        Service.Get(Following, new[] { Kim });
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Following 1", "Followers 0"], Headings(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_the_page_says_so()
    {
        SignIn();
        Service.Unreachable = true;

        var cut = Render<PeoplePage>();

        Assert.StartsWith("Can't connect right now. Check your connection, or try again in a moment.", Words(cut.WaitForElement("[role=alert]")), StringComparison.Ordinal);
    }

    [Fact]
    public void No_friend_invite_is_offered_while_groups_are_off()
    {
        var cut = Open();

        Assert.DoesNotContain("Invite a friend", cut.Markup);
    }

    [Fact]
    public void With_groups_on_a_friend_invite_gives_a_link_to_share()
    {
        FlagsOn.Add(TvTracker.FeatureFlags.WatchGroups);
        Service.On(HttpMethod.Post, "social/api/v1/invites", _ => Service.Json(new GroupInvite("abc123", new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), null)));
        Device.Shares = true;
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("Invite a friend", cut.Markup));
        cut.FindAll("button").Single(b => b.TextContent == "Invite a friend").Click();

        cut.WaitForAssertion(() => Assert.Equal("https://tv.example/invite/abc123", cut.Find(".list-link-url").GetAttribute("value")));
        Assert.Equal(["""{"groupId":null}"""], Service.Sent(HttpMethod.Post, "social/api/v1/invites"));
        cut.FindAll("button").Single(b => b.TextContent == "Share link").Click();
        cut.WaitForAssertion(() => Assert.Equal([("Be my friend on Couch Club", "https://tv.example/invite/abc123")], Device.Shared));
    }

    [Fact]
    public void Trying_again_after_a_failed_invite_asks_for_the_link_again()
    {
        FlagsOn.Add(TvTracker.FeatureFlags.WatchGroups);
        Service.Fails(HttpMethod.Post, "social/api/v1/invites");
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("Invite a friend", cut.Markup));
        cut.FindAll("button").Single(b => b.TextContent == "Invite a friend").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(Alerts(cut)));
        Service.On(HttpMethod.Post, "social/api/v1/invites", _ => Service.Json(new GroupInvite("abc123", new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), null)));

        cut.FindAll("button").Single(b => b.TextContent == "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal("https://tv.example/invite/abc123", cut.Find(".list-link-url").GetAttribute("value")));
        Assert.Empty(Alerts(cut));
    }
}
