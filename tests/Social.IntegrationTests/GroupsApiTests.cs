using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Social.API.Apis;
using Social.API.IntegrationEvents;
using Social.Data;
using TvTracker.IntegrationEvents;

namespace Social.IntegrationTests;

/// <summary>
/// Groups over HTTP: invite links, joining and leaving, and a pick round from its first suggestion to its winner.
/// </summary>
public sealed class GroupsApiTests(SocialApp app) : IClassFixture<SocialApp>
{
    private async Task<(string Id, HttpClient Client)> MemberAsync(string name)
    {
        var id = await app.PersonAsync(name);
        return (id, app.ClientFor(id, name));
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body ?? new { }) };
        using var response = await client.SendAsync(request, Ct);
        return await SocialApp.ReadAsync<T>(response, $"{method} {url}");
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body ?? new { }) };
        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    private async Task<Guid> ShowAsync(string title)
    {
        var show = new ShowCopy { ShowId = Guid.NewGuid(), Title = title };
        await app.HasAsync(show);
        return show.ShowId;
    }

    /// <summary>
    /// A group of the two, made as they would: one creates it and sends its link, the other accepts.
    /// </summary>
    private static async Task<Guid> GroupOfAsync(HttpClient creator, params HttpClient[] others)
    {
        var group = await SendAsync<GroupDto>(creator, HttpMethod.Post, "/api/v1/groups", new NewGroup("Housemates"));
        var invite = await SendAsync<InviteDto>(creator, HttpMethod.Post, "/api/v1/invites", new NewInvite(group.Id));
        foreach (var other in others)
        {
            await SendAsync<AcceptedInviteDto>(other, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept");
        }
        return group.Id;
    }

    [Theory]
    [InlineData("GET", "/api/v1/groups")]
    [InlineData("POST", "/api/v1/groups")]
    [InlineData("POST", "/api/v1/invites")]
    [InlineData("GET", "/api/v1/invites/abc")]
    [InlineData("GET", "/api/v1/rounds/00000000-0000-0000-0000-000000000001")]
    public async Task A_visitor_is_turned_away(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);

        using var response = await app.Visitor.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Accepting_an_invite_makes_the_two_follow_each_other_once()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        // Private: the follow is still approved, since sending the link was her yes.
        var bob = await app.PersonAsync("Bob", isPrivate: true);
        var bobClient = app.ClientFor(bob, "Bob");
        var (_, cyClient) = await MemberAsync("Cy");
        var invite = await SendAsync<InviteDto>(bobClient, HttpMethod.Post, "/api/v1/invites", new NewInvite());

        var preview = await SocialApp.GetAsync<InvitePreviewDto>(adaClient, $"/api/v1/invites/{invite.Code}");
        Assert.Equal(("Bob", null, false), (preview.FromName, preview.GroupName, preview.Yours));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(bobClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept"));

        var accepted = await SendAsync<AcceptedInviteDto>(adaClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept");

        Assert.Equal(bob, accepted.FromUserId);
        await using var db = app.Context();
        Assert.Equal(2, await db.Follows.CountAsync(f => f.Approved && ((f.FollowerId == ada && f.FolloweeId == bob) || (f.FollowerId == bob && f.FolloweeId == ada)), Ct));
        // A link between two people is used up by the first to accept.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(cyClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept"));
    }

    [Fact]
    public async Task An_invite_that_ran_out_or_came_from_someone_blocked_is_not_found()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (_, cyClient) = await MemberAsync("Cy");
        var invite = await SendAsync<InviteDto>(adaClient, HttpMethod.Post, "/api/v1/invites", new NewInvite());
        await app.HasAsync(new UserBlock { BlockerId = bob, BlockedId = ada, CreatedAtUtc = app.Time.GetUtcNow().UtcDateTime });

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(bobClient, HttpMethod.Get, $"/api/v1/invites/{invite.Code}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(bobClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept"));

        await using (var db = app.Context())
        {
            await db.GroupInvites.Where(i => i.Code == invite.Code).ExecuteUpdateAsync(i => i.SetProperty(x => x.ExpiresAtUtc, app.Time.GetUtcNow().UtcDateTime.AddMinutes(-1)), Ct);
        }
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(cyClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept"));
    }

    [Fact]
    public async Task A_groups_link_adds_whoever_accepts_and_only_members_see_the_group()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (_, cyClient) = await MemberAsync("Cy");

        var groupId = await GroupOfAsync(adaClient, bobClient);

        var group = await SocialApp.GetAsync<GroupDto>(bobClient, $"/api/v1/groups/{groupId}");
        Assert.Equal(["Ada", "Bob"], group.Members.Select(m => m.DisplayName));
        Assert.True(group.Members.Single(m => m.UserId == bob).IsYou);
        Assert.Equal(groupId, Assert.Single(await SocialApp.GetAsync<List<GroupSummaryDto>>(bobClient, "/api/v1/groups")).Id);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(cyClient, HttpMethod.Get, $"/api/v1/groups/{groupId}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(cyClient, HttpMethod.Post, "/api/v1/invites", new NewInvite(groupId)));
        Assert.Empty(await SocialApp.GetAsync<List<GroupSummaryDto>>(cyClient, "/api/v1/groups"));
    }

    [Fact]
    public async Task A_group_needs_a_name_and_two_people_before_it_can_pick()
    {
        var (_, adaClient) = await MemberAsync("Ada");

        using var unnamed = await adaClient.PostAsJsonAsync("/api/v1/groups", new NewGroup("  "), Ct);
        await SocialApp.AssertRefusedAsync(unnamed, "name", "Give the group a name of up to 60 characters.");

        var group = await SendAsync<GroupDto>(adaClient, HttpMethod.Post, "/api/v1/groups", new NewGroup("Just me"));
        using var alone = await adaClient.PostAsJsonAsync($"/api/v1/groups/{group.Id}/rounds", new NewRound(), Ct);
        await SocialApp.AssertRefusedAsync(alone, "groupId", "Invite someone first: a pick needs at least two people.");
    }

    [Fact]
    public async Task A_member_who_voted_no_on_the_pick_is_told_so_it_is_not_put_on_their_list()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var dark = await ShowAsync("Dark");
        var round = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(dark));

        round = await SendAsync<RoundDto>(bobClient, HttpMethod.Put, $"/api/v1/rounds/{round.Id}/votes", new VoteRequest(dark, "no"));

        Assert.Equal(dark, round.WinnerShowId);
        await using var db = app.Context();
        var told = (await db.IntegrationEventLogs.AsNoTracking().Where(l => l.EventTypeName.Contains(nameof(GroupPickDecidedIntegrationEvent))).ToListAsync(Ct))
            .Select(l => System.Text.Json.JsonSerializer.Deserialize<GroupPickDecidedIntegrationEvent>(l.Content, System.Text.Json.JsonSerializerOptions.Web)!)
            .Where(e => e.RoundId == round.Id).ToDictionary(e => e.UserId, e => e.VotedNo);
        Assert.Equal(((bool?)false, (bool?)true), (told[ada], told[bob]));
    }

    [Fact]
    public async Task A_round_ends_when_everyone_has_voted_and_tells_each_member_of_the_pick()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (dark, severance) = (await ShowAsync("Dark"), await ShowAsync("Severance"));

        var round = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(bobClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound()));

        // Suggesting a show is a yes to it.
        await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(dark));
        round = await SendAsync<RoundDto>(bobClient, HttpMethod.Post, $"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(severance));
        Assert.True(round.Open);
        Assert.Equal((2, 0, 2), (round.Suggestions.Count, round.Voted, round.SuggestionsLeft));
        Assert.Equal("Ada", round.Suggestions.Single(s => s.ShowId == dark).SuggestedBy);

        round = await SendAsync<RoundDto>(adaClient, HttpMethod.Put, $"/api/v1/rounds/{round.Id}/votes", new VoteRequest(severance, "maybe"));
        Assert.True(round.Open);
        Assert.Equal(1, round.Voted);
        round = await SendAsync<RoundDto>(bobClient, HttpMethod.Put, $"/api/v1/rounds/{round.Id}/votes", new VoteRequest(dark, "yes"));

        Assert.False(round.Open);
        Assert.Equal(dark, round.WinnerShowId);
        Assert.Equal([dark, severance], round.Suggestions.Select(s => s.ShowId));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/rounds/{round.Id}/votes", new VoteRequest(dark, "no")));

        await using var db = app.Context();
        var told = (await db.IntegrationEventLogs.AsNoTracking().Where(l => l.EventTypeName.Contains(nameof(GroupPickDecidedIntegrationEvent))).ToListAsync(Ct))
            .Select(l => System.Text.Json.JsonSerializer.Deserialize<GroupPickDecidedIntegrationEvent>(l.Content, System.Text.Json.JsonSerializerOptions.Web)!)
            .Where(e => e.RoundId == round.Id).ToList();
        Assert.Equal(new[] { ada, bob }.Order(), told.Select(e => e.UserId).Order());
        Assert.All(told, e => Assert.Equal(("Housemates", "Dark", dark, (bool?)false), (e.GroupName, e.ShowTitle, e.ShowId, e.VotedNo)));

        var group = await SocialApp.GetAsync<GroupDto>(adaClient, $"/api/v1/groups/{groupId}");
        Assert.Null(group.OpenRoundId);
        Assert.Equal("Dark", Assert.Single(group.Picks).Title);
    }

    [Fact]
    public async Task A_round_closes_at_its_time_or_when_a_member_closes_it_and_can_end_with_no_pick()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var dark = await ShowAsync("Dark");
        var now = app.Time.GetUtcNow().UtcDateTime;

        using var past = await adaClient.PostAsJsonAsync($"/api/v1/groups/{groupId}/rounds", new NewRound(now.AddMinutes(-1)), Ct);
        await SocialApp.AssertRefusedAsync(past, "closesAtUtc", "Pick a closing time in the next 30 days, or none.");

        var timed = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound(now.AddHours(1)));
        await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{timed.Id}/suggestions", new NewSuggestion(dark));
        // The class's clock only goes forward; nothing else here minds two hours.
        app.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(bobClient, HttpMethod.Put, $"/api/v1/rounds/{timed.Id}/votes", new VoteRequest(dark, "no")));
        var closed = await SocialApp.GetAsync<RoundDto>(bobClient, $"/api/v1/rounds/{timed.Id}");
        Assert.Equal((false, dark), (closed.Open, closed.WinnerShowId));

        // The next one: nothing anyone wanted, closed by hand.
        var second = await SendAsync<RoundDto>(bobClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        await SendAsync<RoundDto>(bobClient, HttpMethod.Post, $"/api/v1/rounds/{second.Id}/suggestions", new NewSuggestion(dark));
        await SendAsync<RoundDto>(bobClient, HttpMethod.Put, $"/api/v1/rounds/{second.Id}/votes", new VoteRequest(dark, "no"));
        second = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{second.Id}/close");
        Assert.Equal((false, null), (second.Open, second.WinnerShowId));
    }

    [Fact]
    public async Task Suggestions_are_three_each_of_known_shows_and_votes_are_yes_maybe_or_no()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (_, cyClient) = await MemberAsync("Cy");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var round = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        var shows = new[] { await ShowAsync("One"), await ShowAsync("Two"), await ShowAsync("Three"), await ShowAsync("Four") };

        foreach (var show in shows[..3])
        {
            await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(show));
        }
        using var fourth = await adaClient.PostAsJsonAsync($"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(shows[3]), Ct);
        await SocialApp.AssertRefusedAsync(fourth, "showId", "You can suggest up to 3 shows a round.");
        using var unknown = await bobClient.PostAsJsonAsync($"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(Guid.NewGuid()), Ct);
        await SocialApp.AssertRefusedAsync(unknown, "showId", "That show isn't known here yet.");
        using var vague = await bobClient.PutAsJsonAsync($"/api/v1/rounds/{round.Id}/votes", new VoteRequest(shows[0], "perhaps"), Ct);
        await SocialApp.AssertRefusedAsync(vague, "value", "Vote yes, maybe or no.");
        using var unsuggested = await bobClient.PutAsJsonAsync($"/api/v1/rounds/{round.Id}/votes", new VoteRequest(shows[3], "yes"), Ct);
        await SocialApp.AssertRefusedAsync(unsuggested, "showId", "That show isn't suggested in this round.");

        // Not theirs to read or vote in.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(cyClient, HttpMethod.Get, $"/api/v1/rounds/{round.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(cyClient, HttpMethod.Put, $"/api/v1/rounds/{round.Id}/votes", new VoteRequest(shows[0], "yes")));
    }

    [Fact]
    public async Task Ideas_come_from_what_sharing_members_follow_and_none_has_started()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var shy = await app.PersonAsync("Shy", shares: false);
        var groupId = await GroupOfAsync(adaClient, bobClient, app.ClientFor(shy, "Shy"));
        var (both, started, withShy) = (await ShowAsync("Both"), await ShowAsync("Started"), await ShowAsync("With Shy"));
        await app.HasAsync(
            new UserShow { UserId = ada, ShowId = both, Followed = true }, new UserShow { UserId = bob, ShowId = both, Followed = true },
            new UserShow { UserId = ada, ShowId = started, Followed = true }, new UserShow { UserId = bob, ShowId = started, Followed = true },
            new UserWatch { UserId = bob, ShowId = started, EpisodeId = Guid.NewGuid(), WatchedAtUtc = app.Time.GetUtcNow().UtcDateTime },
            // Shy doesn't share what they follow: it counts for nothing here.
            new UserShow { UserId = ada, ShowId = withShy, Followed = true }, new UserShow { UserId = shy, ShowId = withShy, Followed = true });

        var round = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());

        var idea = Assert.Single(round.Ideas);
        Assert.Equal((both, "Both", 2), (idea.ShowId, idea.Title, idea.ListedBy));
    }

    [Fact]
    public async Task A_show_the_group_picked_before_is_not_an_idea_again_though_it_is_now_on_their_lists()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (dark, other) = (await ShowAsync("Dark"), await ShowAsync("Other"));
        var first = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{first.Id}/suggestions", new NewSuggestion(dark));
        first = await SendAsync<RoundDto>(bobClient, HttpMethod.Put, $"/api/v1/rounds/{first.Id}/votes", new VoteRequest(dark, "yes"));
        Assert.Equal(dark, first.WinnerShowId);
        // The pick went on both lists, as Catalog puts it there; so did another show, by their own choice.
        await app.HasAsync(
            new UserShow { UserId = ada, ShowId = dark, Followed = true }, new UserShow { UserId = bob, ShowId = dark, Followed = true },
            new UserShow { UserId = ada, ShowId = other, Followed = true }, new UserShow { UserId = bob, ShowId = other, Followed = true });

        var next = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());

        Assert.Equal(other, Assert.Single(next.Ideas).ShowId);
        next = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/rounds/{next.Id}/suggestions", new NewSuggestion(dark));
        Assert.Equal(0, next.Suggestions.Single(s => s.ShowId == dark).ListedBy);
    }

    [Fact]
    public async Task A_rounds_days_are_counted_from_the_services_clock_and_kept_to_a_month()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);

        using var tooLong = await adaClient.PostAsJsonAsync($"/api/v1/groups/{groupId}/rounds", new NewRound(ClosesInDays: 31), Ct);
        await SocialApp.AssertRefusedAsync(tooLong, "closesInDays", "A round can stay open for 1 to 30 days.");
        using var none = await adaClient.PostAsJsonAsync($"/api/v1/groups/{groupId}/rounds", new NewRound(ClosesInDays: 0), Ct);
        await SocialApp.AssertRefusedAsync(none, "closesInDays", "A round can stay open for 1 to 30 days.");

        var round = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound(ClosesInDays: 3));

        Assert.Equal(app.Time.GetUtcNow().UtcDateTime.AddDays(3), round.ClosesAtUtc);
    }

    private async Task<List<GroupNewsIntegrationEvent>> NewsAsync(Guid groupId)
    {
        await using var db = app.Context();
        return [.. (await db.IntegrationEventLogs.AsNoTracking().Where(l => l.EventTypeName.Contains(nameof(GroupNewsIntegrationEvent))).ToListAsync(Ct))
            .Select(l => System.Text.Json.JsonSerializer.Deserialize<GroupNewsIntegrationEvent>(l.Content, System.Text.Json.JsonSerializerOptions.Web)!)
            .Where(e => e.GroupId == groupId)];
    }

    [Fact]
    public async Task A_member_can_add_a_friend_who_is_told_and_nobody_else()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, _) = await MemberAsync("Cy");
        var group = await SendAsync<GroupDto>(adaClient, HttpMethod.Post, "/api/v1/groups", new NewGroup("Housemates"));
        // Ada and Bob become friends by a link without a group; Cy is nobody to Ada.
        var invite = await SendAsync<InviteDto>(adaClient, HttpMethod.Post, "/api/v1/invites", new NewInvite());
        await SendAsync<AcceptedInviteDto>(bobClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept");

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(adaClient, HttpMethod.Post, $"/api/v1/groups/{group.Id}/members", new NewMember(cy)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(bobClient, HttpMethod.Post, $"/api/v1/groups/{group.Id}/members", new NewMember(cy)));
        group = await SendAsync<GroupDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{group.Id}/members", new NewMember(bob));
        // Adding them again changes nothing and tells them nothing more.
        group = await SendAsync<GroupDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{group.Id}/members", new NewMember(bob));

        Assert.Equal(["Ada", "Bob"], group.Members.Select(m => m.DisplayName));
        var news = Assert.Single(await NewsAsync(group.Id));
        Assert.Equal((bob, "Housemates", GroupNewsIntegrationEvent.Added, "Ada"), (news.UserId, news.GroupName, news.Kind, news.ByName));
        Assert.Contains(await SocialApp.GetAsync<List<GroupSummaryDto>>(bobClient, "/api/v1/groups"), g => g.Id == group.Id);
    }

    [Fact]
    public async Task The_other_members_are_told_when_a_round_starts()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);

        await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());

        var news = Assert.Single(await NewsAsync(groupId));
        Assert.Equal((bob, GroupNewsIntegrationEvent.RoundOpened, "Ada"), (news.UserId, news.Kind, news.ByName));
    }

    [Fact]
    public async Task Leaving_takes_your_votes_along_and_the_last_to_leave_takes_the_group()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var dark = await ShowAsync("Dark");
        var round = await SendAsync<RoundDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        await SendAsync<RoundDto>(bobClient, HttpMethod.Post, $"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(dark));

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(bobClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me"));

        round = await SocialApp.GetAsync<RoundDto>(adaClient, $"/api/v1/rounds/{round.Id}");
        var suggestion = Assert.Single(round.Suggestions);
        Assert.Equal((0, "Bob", 1), (suggestion.Yes, suggestion.SuggestedBy, round.Members));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(bobClient, HttpMethod.Get, $"/api/v1/groups/{groupId}"));

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(adaClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me"));
        await using var db = app.Context();
        Assert.False(await db.Groups.AnyAsync(g => g.Id == groupId, Ct));
        Assert.False(await db.PickRounds.AnyAsync(r => r.GroupId == groupId, Ct));
        Assert.False(await db.PickSuggestions.AnyAsync(s => s.RoundId == round.Id, Ct));
    }

    [Fact]
    public async Task A_deleted_members_place_and_votes_go_and_what_they_suggested_stays_without_them()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var dark = await ShowAsync("Dark");
        var round = await SendAsync<RoundDto>(bobClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/rounds", new NewRound());
        await SendAsync<RoundDto>(bobClient, HttpMethod.Post, $"/api/v1/rounds/{round.Id}/suggestions", new NewSuggestion(dark));

        await using (var db = app.Context())
        {
            await new ProfileEventHandlers(db, app.Time).HandleAsync(new UserDeletedIntegrationEvent(bob), Ct);
        }

        round = await SocialApp.GetAsync<RoundDto>(adaClient, $"/api/v1/rounds/{round.Id}");
        var suggestion = Assert.Single(round.Suggestions);
        Assert.Equal((0, null, 1), (suggestion.Yes, suggestion.SuggestedBy, round.Members));
        var group = await SocialApp.GetAsync<GroupDto>(adaClient, $"/api/v1/groups/{groupId}");
        Assert.Equal(ada, Assert.Single(group.Members).UserId);
    }
}
