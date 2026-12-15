using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Groups: the member's groups and starting one, a group with its members, invite link and pick round, and the
/// page an invite link opens.
/// </summary>
public class GroupPagesTests : PageTests
{
    private const string Groups = "social/api/v1/groups";

    private static readonly Guid GroupId = Guid.Parse("70000000-0000-0000-0000-000000000001");
    private static readonly Guid RoundId = Guid.Parse("70000000-0000-0000-0000-000000000002");
    private static readonly Guid Severance = Guid.Parse("70000000-0000-0000-0000-000000000003");
    private static readonly Guid Devs = Guid.Parse("70000000-0000-0000-0000-000000000004");
    private static readonly DateTime Then = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static string GroupPath => $"{Groups}/{GroupId}";

    private static string RoundPath => $"social/api/v1/rounds/{RoundId}";

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    private static WatchGroup Crew(Guid? open = null, PastPick[]? picks = null, int members = 2) => new(GroupId, "Sunday crew",
        [.. new[] { new GroupMember("ann", "Ann", null, true), new GroupMember("bob", "Bob", null, false) }.Take(members)], open, picks ?? [], 10);

    private static PickSuggestion Suggested(Guid show, string title, int yes = 1, string? mine = null, bool yours = false) =>
        new(show, title, null, yours ? "Ann" : "Bob", yours, yes, 0, 0, mine, 0);

    private static PickRound Round(bool open = true, Guid? winner = null, PickSuggestion[]? suggestions = null, PickIdea[]? ideas = null, int left = 3) =>
        new(RoundId, open, null, winner, suggestions ?? [], ideas ?? [], 2, 0, left);

    private IRenderedComponent<GroupPage> OpenGroup()
    {
        SignIn();
        var cut = Render<GroupPage>(p => p.Add(g => g.Id, GroupId));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_groups()
    {
        Service.Get(Groups, new[] { new GroupSummary(GroupId, "Sunday crew", 3, null) });

        var cut = Render<GroupsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to pick shows with a group.", cut.Markup));
        Assert.DoesNotContain("Sunday crew", cut.Markup);
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void A_members_groups_are_listed_with_their_size_and_whether_they_are_choosing()
    {
        Service.Get(Groups, new[] { new GroupSummary(GroupId, "Sunday crew", 3, RoundId), new GroupSummary(Guid.NewGuid(), "Flatmates", 1, null) });
        SignIn();

        var cut = Render<GroupsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Sunday crew 3 members · choosing a show now", "Flatmates 1 member"], Texts(cut, ".person-row")));
        Assert.Equal($"groups/{GroupId}", cut.Find(".person-row a").GetAttribute("href"));
    }

    [Fact]
    public void Starting_a_group_sends_its_name_and_opens_it()
    {
        Service.Get(Groups, Array.Empty<GroupSummary>());
        Service.On(HttpMethod.Post, Groups, _ => Service.Json(Crew(members: 1)));
        SignIn();
        var cut = Render<GroupsPage>();
        cut.WaitForAssertion(() => Assert.Contains("You're not in a group yet.", cut.Markup));

        cut.Find("form input").Change("  Sunday crew ");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal($"groups/{GroupId}", Address.ToBaseRelativePath(Address.Uri)));
        Assert.Equal(["""{"name":"Sunday crew"}"""], Service.Sent(HttpMethod.Post, Groups));
    }

    private static readonly SocialPerson Sam = new("sam", "Sam", 2, 2, IsFollowing: true, FollowsYou: true, IsYou: false);

    /// <summary>
    /// The groups page as a friend's profile links to it.
    /// </summary>
    private IRenderedComponent<GroupsPage> OpenWith(SocialPerson person, params GroupSummary[] groups)
    {
        Service.Get(Groups, groups);
        Service.Get("social/api/v1/people/sam", new SocialPersonPage(person, true, []));
        SignIn();
        Address.NavigateTo("groups?with=sam");
        var cut = Render<GroupsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_friend_can_be_added_to_one_of_the_members_groups()
    {
        Service.On(HttpMethod.Post, $"{GroupPath}/members", _ => Service.Json(Crew()));
        var cut = OpenWith(Sam, new GroupSummary(GroupId, "Sunday crew", 2, null));

        cut.WaitForAssertion(() => Assert.Contains("Start a group with Sam below, or add them to one of yours.", cut.Markup));
        cut.Find("[aria-label='Add Sam to Sunday crew']").Click();

        cut.WaitForAssertion(() => Assert.Equal($"groups/{GroupId}", Address.ToBaseRelativePath(Address.Uri)));
        Assert.Equal(["""{"userId":"sam"}"""], Service.Sent(HttpMethod.Post, $"{GroupPath}/members"));
    }

    [Fact]
    public void A_group_started_with_a_friend_has_them_in_it()
    {
        Service.On(HttpMethod.Post, Groups, _ => Service.Json(Crew(members: 1)));
        Service.On(HttpMethod.Post, $"{GroupPath}/members", _ => Service.Json(Crew()));
        var cut = OpenWith(Sam);
        cut.WaitForAssertion(() => Assert.Contains("Start a group with Sam", cut.Find("form button").TextContent));

        cut.Find("form input").Change("Sunday crew");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal($"groups/{GroupId}", Address.ToBaseRelativePath(Address.Uri)));
        Assert.Equal(["""{"userId":"sam"}"""], Service.Sent(HttpMethod.Post, $"{GroupPath}/members"));
    }

    [Fact]
    public void Someone_who_is_not_a_friend_is_not_offered()
    {
        var cut = OpenWith(Sam with { FollowsYou = false }, new GroupSummary(GroupId, "Sunday crew", 2, null));

        Assert.DoesNotContain("Sam", cut.Markup);
        Assert.Equal("Start a group", cut.Find("form button").TextContent);
    }

    [Fact]
    public void A_group_the_member_is_not_in_says_so()
    {
        var cut = OpenGroup();

        Assert.Contains("This group isn't here, or you're not in it.", Alerts(cut));
    }

    [Fact]
    public void A_group_of_one_is_told_to_invite_someone_before_picking_and_the_link_can_be_shared()
    {
        Service.Get(GroupPath, Crew(members: 1));
        Service.On(HttpMethod.Post, "social/api/v1/invites", _ => Service.Json(new GroupInvite("abc123", Then.AddDays(7), GroupId)));
        Device.Shares = true;
        var cut = OpenGroup();

        Assert.Contains("Invite someone first: a pick needs at least two people.", cut.Markup);
        Assert.DoesNotContain("Start a round", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent == "Invite someone").Click();
        cut.WaitForAssertion(() => Assert.Equal("https://tv.example/invite/abc123", cut.Find(".list-link-url").GetAttribute("value")));
        cut.FindAll("button").Single(b => b.TextContent == "Share link").Click();

        cut.WaitForAssertion(() => Assert.Equal([("Join Sunday crew on Couch Club", "https://tv.example/invite/abc123")], Device.Shared));
        Assert.Equal([$$"""{"groupId":"{{GroupId}}"}"""], Service.Sent(HttpMethod.Post, "social/api/v1/invites"));
    }

    [Fact]
    public void An_open_round_shows_the_suggestions_in_order_and_a_vote_is_sent_and_shown_from_its_answer()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Severance, "Severance", mine: "yes", yours: true), Suggested(Devs, "Devs")]));
        Service.On(HttpMethod.Put, $"{RoundPath}/votes", _ => Service.Json(
            Round(suggestions: [Suggested(Severance, "Severance", mine: "yes", yours: true), Suggested(Devs, "Devs", mine: "maybe")])));
        var cut = OpenGroup();

        Assert.Equal(["Severance", "Devs"], Texts(cut, ".pick-suggestions a.strong"));
        Assert.Contains("1 yes, 0 maybe, 0 no · suggested by you", cut.Markup);
        Assert.Contains("1 yes, 0 maybe, 0 no · suggested by Bob", cut.Markup);
        Assert.Equal("true", cut.Find("[aria-label='Your vote on Severance'] button").GetAttribute("aria-pressed"));
        var reads = Service.Calls.Count(c => c.StartsWith("GET ", StringComparison.Ordinal));
        cut.FindAll("[aria-label='Your vote on Devs'] button").Single(b => b.TextContent == "Maybe").Click();

        cut.WaitForAssertion(() => Assert.Equal("true",
            cut.FindAll("[aria-label='Your vote on Devs'] button").Single(b => b.TextContent == "Maybe").GetAttribute("aria-pressed")));
        // The answer is the round as it now is: nothing is read again for a vote that leaves it open.
        Assert.Equal(reads, Service.Calls.Count(c => c.StartsWith("GET ", StringComparison.Ordinal)));
        Assert.Equal([$$"""{"showId":"{{Devs}}","value":"maybe"}"""], Service.Sent(HttpMethod.Put, $"{RoundPath}/votes"));
    }

    [Fact]
    public void A_member_who_has_suggested_nothing_can_say_they_have_nothing_to_suggest()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Devs, "Devs")]) with { ToSuggest = 1 });
        Service.On(HttpMethod.Post, $"{RoundPath}/pass", _ => Service.Json(Round(suggestions: [Suggested(Devs, "Devs")]) with { Passed = true }));
        var cut = OpenGroup();

        Assert.Contains("waiting for 1 member to suggest a show", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent == "I've nothing to suggest").Click();

        cut.WaitForAssertion(() => Assert.Contains("You've said you have nothing to suggest.", cut.Markup));
        Assert.DoesNotContain("I've nothing to suggest", cut.FindAll("button").Select(b => b.TextContent));
        Assert.DoesNotContain("waiting for", cut.Markup);
    }

    [Fact]
    public void A_member_who_has_suggested_a_show_is_not_asked_whether_they_have_nothing_to_suggest()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Severance, "Severance", mine: "yes", yours: true)]));

        var cut = OpenGroup();

        Assert.DoesNotContain("I've nothing to suggest", cut.Markup);
    }

    [Fact]
    public void An_idea_from_the_members_lists_can_be_suggested()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(ideas: [new PickIdea(Devs, "Devs", null, 2)]));
        Service.On(HttpMethod.Post, $"{RoundPath}/suggestions", _ => Service.Json(Round()));
        var cut = OpenGroup();

        Assert.Contains("On 2 lists, started by none of you", cut.Markup);
        cut.Find("[aria-label='Suggest Devs']").Click();

        cut.WaitForAssertion(() => Assert.Equal([$$"""{"showId":"{{Devs}}"}"""], Service.Sent(HttpMethod.Post, $"{RoundPath}/suggestions")));
    }

    [Fact]
    public void A_member_with_no_suggestions_left_is_not_offered_the_picker_or_ideas()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(ideas: [new PickIdea(Devs, "Devs", null, 2)], left: 0));

        var cut = OpenGroup();

        Assert.Empty(cut.FindAll(".show-picker"));
        Assert.DoesNotContain("Suggest Devs", cut.Markup);
    }

    [Fact]
    public void A_refused_change_says_why()
    {
        Service.Get(GroupPath, Crew());
        Service.On(HttpMethod.Post, $"{GroupPath}/rounds", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"errors":{"groupId":["Invite someone first: a pick needs at least two people."]}}""", System.Text.Encoding.UTF8, "application/problem+json"),
        });
        var cut = OpenGroup();

        cut.FindAll("button").Single(b => b.TextContent == "Start a round").Click();

        cut.WaitForAssertion(() => Assert.Contains("Invite someone first: a pick needs at least two people.", Alerts(cut)));
    }

    [Fact]
    public void A_closed_round_shows_the_pick_which_the_member_can_add_to_their_list()
    {
        Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
        Service.Get(RoundPath, Round(open: false, winner: Severance, suggestions: [Suggested(Severance, "Severance", yes: 2), Suggested(Devs, "Devs")]));
        Service.On(HttpMethod.Post, $"tracking/api/v1/follows/{Severance}", _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = OpenGroup();

        Assert.Contains("The group's pick", cut.Markup);
        Assert.Empty(cut.FindAll("[role='group']"));
        Assert.Contains("Picked before", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent == "Add to my list").Click();

        cut.WaitForAssertion(() => Assert.Contains("On your list.", cut.Markup));
    }

    [Fact]
    public void A_pick_already_on_the_members_list_says_so_and_offers_no_button()
    {
        Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
        Service.Get(RoundPath, Round(open: false, winner: Severance, suggestions: [Suggested(Severance, "Severance", yes: 2)]));
        Service.Get($"tracking/api/v1/follows/{Severance}", new Follow(Severance, "Severance", null, null, WatchStatus.PlanToWatch, 0, 0, Then));

        var cut = OpenGroup();

        cut.WaitForAssertion(() => Assert.Contains("On your list.", cut.Markup));
        Assert.DoesNotContain("Add to my list", cut.Markup);
    }

    [Fact]
    public void A_round_started_with_a_closing_time_sends_its_days_and_one_without_sends_none()
    {
        Service.Get(GroupPath, Crew());
        Service.On(HttpMethod.Post, $"{GroupPath}/rounds", _ => Service.Json(Round()));
        var cut = OpenGroup();

        cut.FindAll("button").Single(b => b.TextContent == "Start a round").Click();
        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, $"{GroupPath}/rounds")));
        cut.Find("select[aria-label='When the round closes']").Change("3");
        cut.FindAll("button").Single(b => b.TextContent == "Start a round").Click();

        cut.WaitForAssertion(() => Assert.Equal(["""{"closesInDays":null}""", """{"closesInDays":3}"""], Service.Sent(HttpMethod.Post, $"{GroupPath}/rounds")));
    }

    [Fact]
    public void The_member_whose_vote_ends_the_round_sees_the_pick_being_added_and_then_on_their_list()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Severance, "Severance", mine: null)]));
        Service.On(HttpMethod.Put, $"{RoundPath}/votes", _ =>
        {
            // The vote ends the round; Catalog hasn't put the pick on the member's list yet.
            Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
            Service.Get(RoundPath, Round(open: false, winner: Severance, suggestions: [Suggested(Severance, "Severance", yes: 2, mine: "yes")]));
            return Service.Json(Round(open: false, winner: Severance));
        });
        SignIn();
        var cut = Render<GroupPage>(p => p.Add(g => g.Id, GroupId).Add(g => g.PickSettlesEvery, TimeSpan.FromMilliseconds(150)));
        cut.WaitForAssertion(() => Assert.Contains("Your vote on Severance", cut.Markup));

        cut.FindAll("[aria-label='Your vote on Severance'] button").Single(b => b.TextContent == "Yes").Click();

        cut.WaitForAssertion(() => Assert.Contains("Adding it to your list…", cut.Markup));
        Assert.DoesNotContain("Add to my list", cut.Markup);
        Service.Get($"tracking/api/v1/follows/{Severance}", new Follow(Severance, "Severance", null, null, WatchStatus.PlanToWatch, 0, 0, Then));
        cut.WaitForAssertion(() => Assert.Contains("On your list.", cut.Markup), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Waiting_for_one_groups_pick_doesnt_touch_the_next_groups_page()
    {
        Guid other = Guid.Parse("70000000-0000-0000-0000-000000000009"), otherRound = Guid.Parse("70000000-0000-0000-0000-00000000000a");
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Severance, "Severance", mine: null)]));
        Service.On(HttpMethod.Put, $"{RoundPath}/votes", _ =>
        {
            Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
            Service.Get(RoundPath, Round(open: false, winner: Severance, suggestions: [Suggested(Severance, "Severance", yes: 2, mine: "yes")]));
            return Service.Json(Round(open: false, winner: Severance));
        });
        // The next group's last pick is already on the member's list.
        Service.Get($"{Groups}/{other}", Crew(picks: [new PastPick(otherRound, Devs, "Devs", null, Then)]) with { Id = other, Name = "Book club" });
        Service.Get($"social/api/v1/rounds/{otherRound}", Round(open: false, winner: Devs, suggestions: [Suggested(Devs, "Devs", yes: 2, mine: "yes")]) with { Id = otherRound });
        Service.Get($"tracking/api/v1/follows/{Devs}", new Follow(Devs, "Devs", null, null, WatchStatus.PlanToWatch, 0, 0, Then));
        SignIn();
        var cut = Render<GroupPage>(p => p.Add(g => g.Id, GroupId).Add(g => g.PickSettlesEvery, TimeSpan.FromMilliseconds(40)));
        cut.WaitForAssertion(() => Assert.Contains("Your vote on Severance", cut.Markup));
        cut.FindAll("[aria-label='Your vote on Severance'] button").Single(b => b.TextContent == "Yes").Click();
        cut.WaitForAssertion(() => Assert.Contains("Adding it to your list…", cut.Markup));

        // The looks for Severance are still going when the page moves to the other group.
        cut.Render(p => p.Add(g => g.Id, other));
        cut.WaitForAssertion(() => Assert.Contains("On your list.", cut.Markup));
        // Long enough for every one of the looks (five, 40 ms apart) to have come and gone.
        Thread.Sleep(400);

        Assert.Contains("Book club", cut.Markup);
        Assert.Contains("On your list.", cut.Markup);
        Assert.DoesNotContain("Add to my list", cut.Markup);
        Assert.DoesNotContain("Adding it to your list…", cut.Markup);
    }

    [Fact]
    public void A_vote_that_ends_a_round_as_the_page_moves_on_starts_no_wait_on_the_next_groups_page()
    {
        Guid other = Guid.Parse("70000000-0000-0000-0000-000000000009"), otherRound = Guid.Parse("70000000-0000-0000-0000-00000000000a");
        IRenderedComponent<GroupPage>? page = null;
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Severance, "Severance", mine: null)]));
        Service.On(HttpMethod.Put, $"{RoundPath}/votes", _ =>
        {
            // The vote ends the round, so the page reads the group again; while that read is out, the member goes
            // to their other group.
            Service.On(HttpMethod.Get, GroupPath, _ =>
            {
                Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
                page!.Render(p => p.Add(g => g.Id, other));
                return Service.Json(Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
            });
            Service.Get(RoundPath, Round(open: false, winner: Severance, suggestions: [Suggested(Severance, "Severance", yes: 2, mine: "yes")]));
            return Service.Json(Round(open: false, winner: Severance));
        });
        // The other group's last pick, which the member voted for, isn't on their list.
        Service.Get($"{Groups}/{other}", Crew(picks: [new PastPick(otherRound, Devs, "Devs", null, Then)]) with { Id = other, Name = "Book club" });
        Service.Get($"social/api/v1/rounds/{otherRound}", Round(open: false, winner: Devs, suggestions: [Suggested(Devs, "Devs", yes: 2, mine: "yes")]) with { Id = otherRound });
        SignIn();
        page = Render<GroupPage>(p => p.Add(g => g.Id, GroupId).Add(g => g.PickSettlesEvery, TimeSpan.FromMilliseconds(40)));
        page.WaitForAssertion(() => Assert.Contains("Your vote on Severance", page.Markup));

        page.FindAll("[aria-label='Your vote on Severance'] button").Single(b => b.TextContent == "Yes").Click();

        // Their page: the pick with its button, and nothing "being added" on the strength of the other group's vote.
        page.WaitForAssertion(() => Assert.Contains("Book club", page.Markup));
        Assert.Contains("Add to my list", page.Markup);
        Assert.DoesNotContain("Adding it to your list…", page.Markup);
    }

    [Fact]
    public void A_member_who_voted_no_on_the_pick_is_offered_the_button_at_once()
    {
        Service.Get(GroupPath, Crew(open: RoundId));
        Service.Get(RoundPath, Round(suggestions: [Suggested(Severance, "Severance", mine: null)]));
        Service.On(HttpMethod.Put, $"{RoundPath}/votes", _ =>
        {
            Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, Severance, "Severance", null, Then)]));
            Service.Get(RoundPath, Round(open: false, winner: Severance, suggestions: [Suggested(Severance, "Severance", yes: 2, mine: "no")]));
            return Service.Json(Round(open: false, winner: Severance));
        });
        var cut = OpenGroup();

        cut.FindAll("[aria-label='Your vote on Severance'] button").Single(b => b.TextContent == "No").Click();

        cut.WaitForAssertion(() => Assert.Contains("Add to my list", cut.Markup));
        Assert.DoesNotContain("Adding it to your list…", cut.Markup);
    }

    [Fact]
    public void A_round_that_closed_with_no_pick_says_so_and_is_not_listed_as_a_pick()
    {
        Service.Get(GroupPath, Crew(picks: [new PastPick(RoundId, null, null, null, Then)]));
        Service.Get(RoundPath, Round(open: false, suggestions: [Suggested(Devs, "Devs", yes: 0)]));

        var cut = OpenGroup();

        Assert.Contains("The last round closed with nothing picked", cut.Markup);
        Assert.DoesNotContain("Picked before", cut.Markup);
        Assert.DoesNotContain("Add to my list", cut.Markup);
    }

    [Fact]
    public void Leaving_a_group_goes_back_to_the_groups()
    {
        Service.Get(GroupPath, Crew());
        Service.On(HttpMethod.Delete, $"{GroupPath}/members/me", _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = OpenGroup();

        cut.FindAll("button").Single(b => b.TextContent == "Leave this group").Click();

        cut.WaitForAssertion(() => Assert.Equal("groups", Address.ToBaseRelativePath(Address.Uri)));
    }

    private IRenderedComponent<InvitePage> OpenInvite()
    {
        SignIn();
        var cut = Render<InvitePage>(p => p.Add(i => i.Code, "abc123"));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void An_invite_that_has_run_out_says_so_and_offers_nothing_to_accept()
    {
        var cut = OpenInvite();

        Assert.Contains("This invite has run out or been used. Ask for a new link.", Alerts(cut));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_members_own_invite_is_not_theirs_to_accept()
    {
        Service.Get("social/api/v1/invites/abc123", new InvitePreview("Ann", null, null, true));

        var cut = OpenInvite();

        Assert.Contains("This is your own invite.", cut.Markup);
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void Accepting_a_groups_invite_opens_the_group()
    {
        Service.Get("social/api/v1/invites/abc123", new InvitePreview("Bob", null, "Sunday crew", false));
        Service.On(HttpMethod.Post, "social/api/v1/invites/abc123/accept", _ => Service.Json(new AcceptedInvite("bob", GroupId)));
        var cut = OpenInvite();

        Assert.Contains("invites you to the group", cut.Markup);
        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.Equal($"groups/{GroupId}", Address.ToBaseRelativePath(Address.Uri)));
    }

    [Fact]
    public void Accepting_a_friends_invite_opens_their_profile()
    {
        Service.Get("social/api/v1/invites/abc123", new InvitePreview("Bob", null, null, false));
        Service.On(HttpMethod.Post, "social/api/v1/invites/abc123/accept", _ => Service.Json(new AcceptedInvite("bob", null)));
        var cut = OpenInvite();

        Assert.Contains("wants to be friends", cut.Markup);
        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.Equal("users/bob", Address.ToBaseRelativePath(Address.Uri)));
    }

    [Fact]
    public void An_invite_used_by_someone_else_meanwhile_says_it_is_gone()
    {
        Service.Get("social/api/v1/invites/abc123", new InvitePreview("Bob", null, null, false));
        var cut = OpenInvite();

        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.Contains("This invite has run out or been used. Ask for a new link.", Alerts(cut)));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void One_groups_invite_link_is_not_shown_on_the_next_group()
    {
        var other = Guid.Parse("70000000-0000-0000-0000-000000000009");
        Service.Get(GroupPath, Crew());
        Service.Get($"{Groups}/{other}", Crew() with { Id = other, Name = "Book club" });
        Service.On(HttpMethod.Post, "social/api/v1/invites", _ => Service.Json(new GroupInvite("abc123", Then.AddDays(7), GroupId)));
        var cut = OpenGroup();
        cut.FindAll("button").Single(b => b.TextContent == "Invite someone").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".list-link-url")));

        // The same page, as a link from one group to another leaves it.
        cut.Render(p => p.Add(g => g.Id, other));

        cut.WaitForAssertion(() => Assert.Contains("Book club", cut.Markup));
        Assert.Empty(cut.FindAll(".list-link-url"));
    }
}
