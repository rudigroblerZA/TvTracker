using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Social.API.Apis;
using Social.Data;

namespace Social.IntegrationTests;

/// <summary>
/// A member's own corner of Social over HTTP: their profile and settings, following and being followed, follow
/// requests to a private profile, blocks, and what another service may ask about blocks.
/// </summary>
public sealed class FollowsApiTests(SocialApp app) : IClassFixture<SocialApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string userId = $"user-{Guid.NewGuid():N}";

    private HttpClient Me => app.ClientFor(userId, "Ada Lovelace");

    private static async Task<FollowStateDto> FollowAsync(HttpClient client, string whom)
    {
        using var response = await client.PostAsync($"/api/v1/people/{whom}/follow", null, Ct);
        return await SocialApp.ReadAsync<FollowStateDto>(response);
    }

    [Theory]
    [InlineData("GET", "/api/v1/me/social")]
    [InlineData("GET", "/api/v1/me/follow-requests")]
    [InlineData("GET", "/api/v1/me/blocks")]
    [InlineData("GET", "/api/v1/me/export")]
    [InlineData("GET", "/api/v1/feed")]
    [InlineData("GET", "/api/v1/people?q=ada")]
    [InlineData("GET", "/api/v1/people/someone")]
    [InlineData("POST", "/api/v1/people/someone/follow")]
    [InlineData("POST", "/api/v1/people/someone/block")]
    [InlineData("GET", "/api/v1/people/someone/together")]
    [InlineData("GET", "/api/v1/people/someone/tonight")]
    [InlineData("GET", "/api/v1/internal/blocks/between?a=x&b=y")]
    public async Task A_visitor_is_turned_away(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);

        using var response = await app.Visitor.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_first_visit_makes_a_public_sharing_profile_under_the_sign_in_name()
    {
        var mine = await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social");
        using var nameless = app.ClientFor($"user-{Guid.NewGuid():N}");
        var theirs = await SocialApp.GetAsync<MySocialDto>(nameless, "/api/v1/me/social");

        Assert.Equal(new MySocialDto(userId, "Ada Lovelace", true, 0, 0, false, 0), mine);
        Assert.Equal("TV Tracker user", theirs.DisplayName);
        await using var db = app.Context();
        Assert.Equal("Ada Lovelace", (await db.Profiles.SingleAsync(p => p.UserId == userId, Ct)).DisplayName);
    }

    [Fact]
    public async Task A_profile_identity_already_sent_keeps_its_name()
    {
        var known = await app.PersonAsync("Countess of Lovelace");
        using var client = app.ClientFor(known, "Ada");

        var mine = await SocialApp.GetAsync<MySocialDto>(client, "/api/v1/me/social");

        Assert.Equal("Countess of Lovelace", mine.DisplayName);
    }

    [Fact]
    public async Task Settings_change_only_what_is_sent()
    {
        using var hidden = await Me.PutAsJsonAsync("/api/v1/me/social/settings", new SocialSettings(false), Ct);
        using var closed = await Me.PutAsJsonAsync("/api/v1/me/social/settings", new SocialSettings(null, true), Ct);

        Assert.Equal(new SocialSettings(false, false), await SocialApp.ReadAsync<SocialSettings>(hidden));
        Assert.Equal(new SocialSettings(false, true), await SocialApp.ReadAsync<SocialSettings>(closed));
        var mine = await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social");
        Assert.Equal((false, true), (mine.ShareActivity, mine.Private));
    }

    [Fact]
    public async Task Following_a_public_profile_takes_effect_at_once_and_shows_on_both_sides()
    {
        var grace = await app.PersonAsync("Grace Hopper");
        using var hers = app.ClientFor(grace);

        var state = await FollowAsync(Me, grace);
        var again = await FollowAsync(Me, grace);

        Assert.Equal(new FollowStateDto(true, false), state);
        Assert.Equal(state, again);
        Assert.Equal(1, (await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social")).Following);
        Assert.Equal(1, (await SocialApp.GetAsync<MySocialDto>(hers, "/api/v1/me/social")).Followers);
        var follower = Assert.Single(await SocialApp.GetAsync<List<PersonDto>>(hers, $"/api/v1/people/{grace}/followers"));
        Assert.Equal((userId, "Ada Lovelace", true, false, 1), (follower.UserId, follower.DisplayName, follower.FollowsYou, follower.IsFollowing, follower.Following));
        var followee = Assert.Single(await SocialApp.GetAsync<List<PersonDto>>(Me, $"/api/v1/people/{userId}/following"));
        Assert.Equal((grace, true, 1), (followee.UserId, followee.IsFollowing, followee.Followers));
        await using var db = app.Context();
        var follow = await db.Follows.SingleAsync(f => f.FollowerId == userId, Ct);
        Assert.Equal((grace, true), (follow.FolloweeId, follow.Approved));
    }

    [Fact]
    public async Task Nobody_follows_themselves_or_someone_who_is_not_there()
    {
        using var myself = await Me.PostAsync($"/api/v1/people/{userId}/follow", null, Ct);
        using var nobody = await Me.PostAsync("/api/v1/people/nobody-at-all/follow", null, Ct);

        await SocialApp.AssertRefusedAsync(myself, "userId", "You can't follow yourself.");
        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Follows.AnyAsync(f => f.FollowerId == userId, Ct));
    }

    [Fact]
    public async Task Following_a_private_profile_is_a_request_until_its_owner_approves()
    {
        var owner = await app.PersonAsync("Private Person", isPrivate: true);
        using var theirs = app.ClientFor(owner);

        var asked = await FollowAsync(Me, owner);
        var waiting = await SocialApp.GetAsync<MySocialDto>(theirs, "/api/v1/me/social");
        var requests = await SocialApp.GetAsync<List<PersonDto>>(theirs, "/api/v1/me/follow-requests");
        var page = await SocialApp.GetAsync<PersonPageDto>(Me, $"/api/v1/people/{owner}");
        using var approved = await theirs.PostAsync($"/api/v1/me/follow-requests/{userId}/approve", null, Ct);
        using var approvedAgain = await theirs.PostAsync($"/api/v1/me/follow-requests/{userId}/approve", null, Ct);

        Assert.Equal(new FollowStateDto(false, true), asked);
        Assert.Equal((0, 1), (waiting.Followers, waiting.Requests));
        Assert.Equal(userId, Assert.Single(requests).UserId);
        Assert.Equal((false, true, true, false), (page.Person.IsFollowing, page.Person.Requested, page.Person.Private, page.CanSee));
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, approvedAgain.StatusCode);
        Assert.Equal(new FollowStateDto(true, false), await FollowAsync(Me, owner));
        var after = await SocialApp.GetAsync<MySocialDto>(theirs, "/api/v1/me/social");
        Assert.Equal((1, 0), (after.Followers, after.Requests));
    }

    [Fact]
    public async Task A_request_is_its_recipients_alone_to_approve_or_decline()
    {
        var owner = await app.PersonAsync("Private Person", isPrivate: true);
        var asker = await app.PersonAsync("Hopeful");
        await app.FollowsAsync(asker, owner, approved: false);
        using var theirs = app.ClientFor(owner);

        using var approvedByMe = await Me.PostAsync($"/api/v1/me/follow-requests/{asker}/approve", null, Ct);
        using var declinedByMe = await Me.DeleteAsync($"/api/v1/me/follow-requests/{asker}", Ct);
        var stillWaiting = await SocialApp.GetAsync<List<PersonDto>>(theirs, "/api/v1/me/follow-requests");
        using var declined = await theirs.DeleteAsync($"/api/v1/me/follow-requests/{asker}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, approvedByMe.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, declinedByMe.StatusCode);
        Assert.Equal(asker, Assert.Single(stillWaiting).UserId);
        Assert.Equal(HttpStatusCode.NoContent, declined.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Follows.AnyAsync(f => f.FolloweeId == owner, Ct));
    }

    [Fact]
    public async Task Declining_leaves_an_approved_follower_alone()
    {
        var follower = await app.PersonAsync("Already In");
        await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social");
        await app.FollowsAsync(follower, userId);

        using var declined = await Me.DeleteAsync($"/api/v1/me/follow-requests/{follower}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, declined.StatusCode);
        Assert.Equal(1, (await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social")).Followers);
    }

    [Fact]
    public async Task Opening_a_private_profile_lets_in_everyone_who_was_waiting()
    {
        using var closed = await Me.PutAsJsonAsync("/api/v1/me/social/settings", new SocialSettings(null, true), Ct);
        var asker = await app.PersonAsync("Hopeful");
        using var theirs = app.ClientFor(asker);
        var asked = await FollowAsync(theirs, userId);

        using var opened = await Me.PutAsJsonAsync("/api/v1/me/social/settings", new SocialSettings(null, false), Ct);

        Assert.Equal(new FollowStateDto(false, true), asked);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var mine = await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social");
        Assert.Equal((1, 0, false), (mine.Followers, mine.Requests, mine.Private));
    }

    [Fact]
    public async Task Unfollowing_ends_the_follow_and_leaves_the_others_follow_back_alone()
    {
        var grace = await app.PersonAsync("Grace Hopper");
        await FollowAsync(Me, grace);
        await app.FollowsAsync(grace, userId);

        using var unfollowed = await Me.DeleteAsync($"/api/v1/people/{grace}/follow", Ct);

        Assert.Equal(HttpStatusCode.NoContent, unfollowed.StatusCode);
        var mine = await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social");
        Assert.Equal((0, 1), (mine.Following, mine.Followers));
    }

    [Fact]
    public async Task Blocking_ends_both_follows_and_hides_each_from_the_other()
    {
        var troll = await app.PersonAsync("Trollface");
        using var theirs = app.ClientFor(troll);
        await FollowAsync(Me, troll);
        await app.FollowsAsync(troll, userId);

        using var blocked = await Me.PostAsync($"/api/v1/people/{troll}/block", null, Ct);
        using var blockedAgain = await Me.PostAsync($"/api/v1/people/{troll}/block", null, Ct);
        using var theirViewOfMe = await theirs.GetAsync($"/api/v1/people/{userId}", Ct);
        using var theirFollow = await theirs.PostAsync($"/api/v1/people/{userId}/follow", null, Ct);
        using var theirViewOfMyFollowers = await theirs.GetAsync($"/api/v1/people/{userId}/followers", Ct);
        using var myViewOfThem = await Me.GetAsync($"/api/v1/people/{troll}", Ct);
        using var myFollow = await Me.PostAsync($"/api/v1/people/{troll}/follow", null, Ct);
        var theirSearch = await SocialApp.GetAsync<List<PersonDto>>(theirs, "/api/v1/people?q=lovelace");
        var blocks = await SocialApp.GetAsync<List<PersonDto>>(Me, "/api/v1/me/blocks");
        var theirBlocks = await SocialApp.GetAsync<List<PersonDto>>(theirs, "/api/v1/me/blocks");

        Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, blockedAgain.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, theirViewOfMe.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, theirFollow.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, theirViewOfMyFollowers.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, myViewOfThem.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, myFollow.StatusCode);
        Assert.DoesNotContain(theirSearch, p => p.UserId == userId);
        var listed = Assert.Single(blocks);
        Assert.Equal((troll, "Trollface", true, false, false), (listed.UserId, listed.DisplayName, listed.BlockedByYou, listed.IsFollowing, listed.FollowsYou));
        Assert.Empty(theirBlocks);
        await using var db = app.Context();
        Assert.False(await db.Follows.AnyAsync(f => f.FollowerId == userId || f.FolloweeId == userId, Ct));
        Assert.Equal(1, await db.Blocks.CountAsync(b => b.BlockerId == userId, Ct));
    }

    [Fact]
    public async Task Only_the_one_who_blocked_can_lift_the_block()
    {
        await SocialApp.GetAsync<MySocialDto>(Me, "/api/v1/me/social");
        var troll = await app.PersonAsync("Trollface");
        using var theirs = app.ClientFor(troll);
        using var blocked = await Me.PostAsync($"/api/v1/people/{troll}/block", null, Ct);

        using var liftedByThem = await theirs.DeleteAsync($"/api/v1/people/{userId}/block", Ct);
        using var stillHidden = await theirs.GetAsync($"/api/v1/people/{userId}", Ct);
        using var lifted = await Me.DeleteAsync($"/api/v1/people/{troll}/block", Ct);
        var visible = await SocialApp.GetAsync<PersonPageDto>(theirs, $"/api/v1/people/{userId}");

        Assert.Equal(HttpStatusCode.NoContent, liftedByThem.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stillHidden.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, lifted.StatusCode);
        Assert.Equal((userId, false, false), (visible.Person.UserId, visible.Person.IsFollowing, visible.Person.FollowsYou));
    }

    [Fact]
    public async Task Nobody_blocks_themselves_or_someone_who_is_not_there()
    {
        using var myself = await Me.PostAsync($"/api/v1/people/{userId}/block", null, Ct);
        using var nobody = await Me.PostAsync("/api/v1/people/nobody-at-all/block", null, Ct);

        await SocialApp.AssertRefusedAsync(myself, "userId", "You can't block yourself.");
        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Blocks.AnyAsync(b => b.BlockerId == userId, Ct));
    }

    [Fact]
    public async Task Whether_two_members_have_a_block_between_them_is_for_services_to_ask_not_members()
    {
        var (blocker, blockedOne, bystander) = (await app.PersonAsync("Blocker"), await app.PersonAsync("Blocked"), await app.PersonAsync("Bystander"));
        await app.HasAsync(new UserBlock { BlockerId = blocker, BlockedId = blockedOne, CreatedAtUtc = app.Time.GetUtcNow().UtcDateTime });
        using var service = app.Service();
        using var otherService = app.Service("some-other-client");

        using var asMember = await Me.GetAsync($"/api/v1/internal/blocks/between?a={blocker}&b={blockedOne}", Ct);
        using var asOtherService = await otherService.GetAsync($"/api/v1/internal/blocks/between?a={blocker}&b={blockedOne}", Ct);
        var oneWay = await SocialApp.GetAsync<BlockedBetweenDto>(service, $"/api/v1/internal/blocks/between?a={blocker}&b={blockedOne}");
        var theOther = await SocialApp.GetAsync<BlockedBetweenDto>(service, $"/api/v1/internal/blocks/between?a={blockedOne}&b={blocker}");
        var neither = await SocialApp.GetAsync<BlockedBetweenDto>(service, $"/api/v1/internal/blocks/between?a={blocker}&b={bystander}");

        Assert.Equal(HttpStatusCode.Forbidden, asMember.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asOtherService.StatusCode);
        Assert.True(oneWay.Blocked);
        Assert.True(theOther.Blocked);
        Assert.False(neither.Blocked);
    }

    [Fact]
    public async Task The_export_holds_the_members_own_profile_follows_blocks_and_activity()
    {
        var (grace, troll, stranger) = (await app.PersonAsync("Grace Hopper"), await app.PersonAsync("Trollface"), await app.PersonAsync("Stranger"));
        var (myShow, theirShow) = (Guid.NewGuid(), Guid.NewGuid());
        await FollowAsync(Me, grace);
        await app.FollowsAsync(grace, userId);
        await app.FollowsAsync(stranger, grace);
        using var blocked = await Me.PostAsync($"/api/v1/people/{troll}/block", null, Ct);
        var now = app.Time.GetUtcNow().UtcDateTime;
        await app.HasAsync(
            new Activity { Id = Guid.NewGuid(), UserId = userId, Kind = ActivityKinds.Rated, ShowId = myShow, Stars = 5, OccurredAtUtc = now },
            new Activity { Id = Guid.NewGuid(), UserId = grace, Kind = ActivityKinds.Rated, ShowId = theirShow, Stars = 1, OccurredAtUtc = now });

        var export = await SocialApp.GetAsync<System.Text.Json.JsonElement>(Me, "/api/v1/me/export");

        Assert.Equal("Ada Lovelace", export.GetProperty("profile").GetProperty("displayName").GetString());
        Assert.Equal(grace, Assert.Single(export.GetProperty("following").EnumerateArray()).GetProperty("followeeId").GetString());
        Assert.Equal(grace, Assert.Single(export.GetProperty("followers").EnumerateArray()).GetProperty("followerId").GetString());
        Assert.Equal(troll, Assert.Single(export.GetProperty("blocked").EnumerateArray()).GetProperty("blockedId").GetString());
        var activity = Assert.Single(export.GetProperty("activity").EnumerateArray());
        Assert.Equal((myShow, 5), (activity.GetProperty("showId").GetGuid(), activity.GetProperty("stars").GetInt32()));
        Assert.DoesNotContain(stranger, export.GetRawText());
        Assert.DoesNotContain(theirShow.ToString(), export.GetRawText());
    }
}
