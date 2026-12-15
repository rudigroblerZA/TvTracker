using System.Linq.Expressions;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Social.API.Picks;
using Social.Data;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.Apis;

public record GroupSummaryDto(Guid Id, string Name, int Members, Guid? OpenRoundId);

public record GroupMemberDto(string UserId, string DisplayName, string? Avatar, bool IsYou);

/// <param name="ShowId">Null for a round that closed with nothing picked.</param>
public record PastPickDto(Guid RoundId, Guid? ShowId, string? Title, string? PosterUrl, DateTime ClosedAtUtc);

public record GroupDto(Guid Id, string Name, IReadOnlyList<GroupMemberDto> Members, Guid? OpenRoundId, IReadOnlyList<PastPickDto> Picks, int MaxMembers);

public record NewGroup(string? Name);

public record NewInvite(Guid? GroupId = null);

public record NewMember(string? UserId);

public record InviteDto(string Code, DateTime ExpiresAtUtc, Guid? GroupId);

/// <param name="Yours">The caller made this invite: there is nothing for them to accept.</param>
public record InvitePreviewDto(string FromName, string? FromAvatar, string? GroupName, bool Yours);

public record AcceptedInviteDto(string FromUserId, Guid? GroupId);

/// <param name="ClosesInDays">How long the round stays open, counted from when the service opens it; 1 to 30. Null
/// for a round with no closing time.</param>
public record NewRound(int? ClosesInDays = null);

public record NewSuggestion(Guid ShowId);

/// <param name="Value">"yes", "maybe" or "no".</param>
public record VoteRequest(Guid ShowId, string? Value);

/// <param name="SuggestedBy">Their name; null once they have left the app.</param>
/// <param name="MyVote">"yes", "maybe", "no", or null before the caller voted.</param>
/// <param name="ListedBy">How many members who share their activity already have it on their list.</param>
public record SuggestionDto(Guid ShowId, string? Title, string? PosterUrl, string? SuggestedBy, bool Yours, int Yes, int Maybe, int No, string? MyVote, int ListedBy);

public record IdeaDto(Guid ShowId, string? Title, string? PosterUrl, int ListedBy);

/// <param name="Suggestions">Best placed first.</param>
/// <param name="Ideas">Shows to suggest, while the round is open: on several members' lists and started by none.</param>
/// <param name="Voted">How many members have voted on everything suggested so far.</param>
/// <param name="SuggestionsLeft">How many more the caller may add.</param>
/// <param name="ToSuggest">How many members have neither suggested a show nor said they have none: the round waits for them.</param>
/// <param name="Passed">Whether the caller has said they have nothing to suggest.</param>
public record RoundDto(Guid Id, bool Open, DateTime? ClosesAtUtc, Guid? WinnerShowId, IReadOnlyList<SuggestionDto> Suggestions, IReadOnlyList<IdeaDto> Ideas, int Members, int Voted, int SuggestionsLeft,
    int ToSuggest, bool Passed);

/// <summary>
/// Groups and their pick rounds: a few people who choose the next show to start together.
/// <list type="bullet">
/// <item><b>Joining</b> is by invite link: accepting one makes the two people follow each other (approved), and a
/// group's link also adds whoever accepts to the group. A member can also add a friend (someone they follow and who
/// follows them, both approved) without a link; the friend is told, and can leave.</item>
/// <item><b>Members are equal:</b> any of them can invite, open a round and close it. Leaving is each member's own
/// choice, and a group nobody is left in goes, with its rounds.</item>
/// <item><b>Blocks:</b> nobody joins a group that has someone in it they have blocked or been blocked by, and the two
/// of a block don't stay in one: whoever made the group, and has been in it since, puts the member they block out
/// of it, as if that member had left, and anyone else who blocks a member leaves it themselves.</item>
/// <item><b>Limits</b> on a group's size and on how many groups one person is in are counted and added to under a
/// lock (<see cref="LockAsync"/>), so two people joining at once can't both take the last place.</item>
/// <item><b>News:</b> the other members are told when a round opens (<see cref="GroupNewsIntegrationEvent"/>).</item>
/// <item><b>A round</b> ends when every member has suggested a show (or said they have none to suggest) and voted on
/// every suggestion, at its closing time, or when a member closes it. Its time is looked at when someone reads the
/// group or the round, and once a minute by <see cref="DueRoundCloser"/> for the rounds nobody is looking at.</item>
/// <item><b>The pick</b> is told to each member (<see cref="GroupPickDecidedIntegrationEvent"/>), and Catalog puts it
/// on the list of everyone who didn't vote no on it, as a show they plan to watch.</item>
/// <item><b>What members see of each other:</b> names, suggestions and votes. What a member follows and has watched
/// counts towards ideas and "on N lists" only while they share their activity.</item>
/// </list>
/// The rules themselves are <see cref="PickRules"/>.
/// </summary>
public static class GroupsApi
{
    private const int MaxOpenInvitesEach = 20;
    private const int PastPicks = 10;
    private static readonly TimeSpan InviteLasts = TimeSpan.FromDays(7);
    private static readonly TimeSpan LongestRound = TimeSpan.FromDays(30);

    public static void MapGroupsApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization().RequireFeature(FeatureFlags.Social).RequireFeature(FeatureFlags.WatchGroups);
        api.MapPost("/invites", CreateInviteAsync);
        api.MapGet("/invites/{code}", GetInviteAsync);
        api.MapPost("/invites/{code}/accept", AcceptInviteAsync);
        api.MapGet("/groups", GetGroupsAsync);
        api.MapPost("/groups", CreateGroupAsync);
        api.MapGet("/groups/{groupId:guid}", GetGroupAsync);
        api.MapPost("/groups/{groupId:guid}/members", AddMemberAsync);
        api.MapDelete("/groups/{groupId:guid}/members/me", LeaveAsync);
        api.MapPost("/groups/{groupId:guid}/rounds", OpenRoundAsync);
        api.MapGet("/rounds/{roundId:guid}", GetRoundAsync);
        api.MapPost("/rounds/{roundId:guid}/suggestions", SuggestAsync);
        api.MapPut("/rounds/{roundId:guid}/votes", VoteAsync);
        api.MapPost("/rounds/{roundId:guid}/pass", PassAsync);
        api.MapPost("/rounds/{roundId:guid}/close", CloseRoundAsync);
    }

    private static Dictionary<string, string[]> Error(string field, string message) => new() { [field] = [message] };

    internal static Task<bool> IsMemberAsync(SocialContext db, Guid groupId, string me, CancellationToken ct) =>
        db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == me, ct);

    private static Task<int> MemberCountAsync(SocialContext db, Guid groupId, CancellationToken ct) => db.GroupMembers.CountAsync(m => m.GroupId == groupId, ct);

    private static Task<int> GroupCountAsync(SocialContext db, string userId, CancellationToken ct) => db.GroupMembers.CountAsync(m => m.UserId == userId, ct);

    internal static Task<string> GroupNameAsync(SocialContext db, Guid groupId, CancellationToken ct) =>
        db.Groups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.Name).SingleAsync(ct);

    /// <summary>
    /// Whether <paramref name="userId"/> has blocked, or been blocked by, anyone in the group.
    /// </summary>
    private static Task<bool> BlockedWithAMemberAsync(SocialContext db, Guid groupId, string userId, CancellationToken ct)
    {
        var blocked = Visibility.BlockedWith(db, userId);
        return db.GroupMembers.AnyAsync(m => m.GroupId == groupId && blocked.Contains(m.UserId), ct);
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction, which is what the locks it takes last for.
    /// </summary>
    internal static Task<T> InTransactionAsync<T>(SocialContext db, Func<Task<T>> work, CancellationToken ct) =>
        // In the caller's transaction when there is one: the work is then part of theirs, all or nothing with it.
        db.Database.CurrentTransaction is not null ? work() : db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await work();
            await transaction.CommitAsync(ct);
            return result;
        });

    /// <summary>
    /// Waits its turn for a group's places or a person's count of groups, until the transaction ends: whoever counts
    /// members and then adds one holds this in between. Always the group before the person, so two never wait on
    /// each other.
    /// </summary>
    internal static async Task LockAsync(SocialContext db, string what, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({what}, 0))", ct);

    /// <summary>
    /// <see cref="LockAsync(SocialContext, string, CancellationToken)"/> for several things in one statement, always
    /// in the same order (their names'), so two callers taking the same ones never wait on each other.
    /// </summary>
    internal static async Task LockAllAsync(SocialContext db, IEnumerable<string> what, CancellationToken ct)
    {
        var names = what.Distinct().ToArray();
        if (names.Length > 0)
        {
            // The locks are taken as the sorted rows are read: a volatile function in the select list runs after the sort.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended(name, 0)) FROM (SELECT name FROM unnest({names}) AS name ORDER BY name) AS sorted", ct);
        }
    }

    private static Task LockGroupAsync(SocialContext db, Guid groupId, CancellationToken ct) => LockAsync(db, $"group:{groupId}", ct);

    private static Task LockMemberAsync(SocialContext db, string userId, CancellationToken ct) => LockAsync(db, $"groups-of:{userId}", ct);

    private static bool IsOver(PickRound round, DateTime now) => round.ClosedAtUtc is not null || PickRules.Due(round.ClosesAtUtc, now);

    // ---- Invites ----

    private static async Task<Results<Ok<InviteDto>, NotFound, ValidationProblem>> CreateInviteAsync(
        NewInvite request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        var now = time.GetUtcNow().UtcDateTime;
        var uses = 1;
        if (request.GroupId is { } groupId)
        {
            if (!await IsMemberAsync(db, groupId, me, ct))
            {
                return TypedResults.NotFound();
            }
            uses = PickRules.MaxMembers - await MemberCountAsync(db, groupId, ct);
            if (uses <= 0)
            {
                return TypedResults.ValidationProblem(Error("groupId", $"A group can have at most {PickRules.MaxMembers} members."));
            }
        }
        // The link they were given before, while it has most of its time left: a page that asks again on every visit
        // gets the same one, not a new row each time until none are left to give.
        var fresh = now + (InviteLasts / 2);
        if (await db.GroupInvites.AsNoTracking().Where(i => i.FromUserId == me && i.GroupId == request.GroupId && i.ExpiresAtUtc > fresh && i.UsesLeft > 0)
                .OrderByDescending(i => i.ExpiresAtUtc).FirstOrDefaultAsync(ct) is { } given)
        {
            return TypedResults.Ok(new InviteDto(given.Code, given.ExpiresAtUtc, given.GroupId));
        }
        if (await db.GroupInvites.CountAsync(i => i.FromUserId == me && i.ExpiresAtUtc > now && i.UsesLeft > 0, ct) >= MaxOpenInvitesEach)
        {
            return TypedResults.ValidationProblem(Error("groupId", $"You have {MaxOpenInvitesEach} invites waiting. They last a week; try again when one has been used or run out."));
        }

        var invite = new GroupInvite
        {
            Code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            FromUserId = me,
            GroupId = request.GroupId,
            UsesLeft = uses,
            CreatedAtUtc = now,
            ExpiresAtUtc = now + InviteLasts
        };
        db.GroupInvites.Add(invite);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new InviteDto(invite.Code, invite.ExpiresAtUtc, invite.GroupId));
    }

    /// <summary>
    /// An invite that can still be accepted by the caller: not run out or used up, not from someone blocked either
    /// way, and not to a group with someone in it the caller has blocked or been blocked by.
    /// </summary>
    private static async Task<GroupInvite?> UsableInviteAsync(SocialContext db, string code, string me, DateTime now, CancellationToken ct)
    {
        var invite = await db.GroupInvites.SingleOrDefaultAsync(i => i.Code == code, ct);
        if (invite is null || invite.ExpiresAtUtc <= now || invite.UsesLeft <= 0
            || await Visibility.BlockedWith(db, me).ContainsAsync(invite.FromUserId, ct))
        {
            return null;
        }
        // A group's invite is only as good as its sender's place in the group.
        return invite.GroupId is { } groupId && (!await IsMemberAsync(db, groupId, invite.FromUserId, ct) || await BlockedWithAMemberAsync(db, groupId, me, ct))
            ? null
            : invite;
    }

    private static async Task<Results<Ok<InvitePreviewDto>, NotFound>> GetInviteAsync(
        string code, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await UsableInviteAsync(db, code, me, time.GetUtcNow().UtcDateTime, ct) is not { } invite
            || await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == invite.FromUserId, ct) is not { } from)
        {
            return TypedResults.NotFound();
        }
        var group = invite.GroupId is { } groupId ? await db.Groups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.Name).SingleOrDefaultAsync(ct) : null;
        return TypedResults.Ok(new InvitePreviewDto(from.DisplayName, from.Avatar, group, invite.FromUserId == me));
    }

    /// <summary>
    /// Both now follow each other, approved whatever either profile's privacy says: sending the link and accepting it
    /// is each one's yes. A group's link also adds the caller to the group.
    /// </summary>
    private static async Task<Results<Ok<AcceptedInviteDto>, NotFound, ValidationProblem, Conflict>> AcceptInviteAsync(
        string code, ClaimsPrincipal user, SocialContext db, TimeProvider time, Branding brand, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        var now = time.GetUtcNow().UtcDateTime;
        if (await UsableInviteAsync(db, code, me, now, ct) is not { } found)
        {
            return TypedResults.NotFound();
        }
        if (found.FromUserId == me)
        {
            return TypedResults.ValidationProblem(Error("code", "This is your own invite: send it to someone else."));
        }
        // Their very first request can be this one.
        await SocialApi.EnsureProfileAsync(user, db, time, brand, ct);
        try
        {
            return await InTransactionAsync(db, () => AcceptAsync(db, code, me, now, ct), ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || SocialApi.IsUniqueViolation(ex))
        {
            // Someone took the invite's last use, or the same person accepted twice at once: asking again settles it.
            return TypedResults.Conflict();
        }
    }

    /// <summary>
    /// The accepting itself, in a transaction: the invite is read again there, and the group's places and the
    /// caller's count of groups are counted under their locks.
    /// </summary>
    private static async Task<Results<Ok<AcceptedInviteDto>, NotFound, ValidationProblem, Conflict>> AcceptAsync(
        SocialContext db, string code, string me, DateTime now, CancellationToken ct)
    {
        if (await UsableInviteAsync(db, code, me, now, ct) is not { } invite)
        {
            return TypedResults.NotFound();
        }
        var joins = false;
        if (invite.GroupId is { } groupId)
        {
            await LockGroupAsync(db, groupId, ct);
            await LockMemberAsync(db, me, ct);
            if (!await IsMemberAsync(db, groupId, me, ct))
            {
                if (await MemberCountAsync(db, groupId, ct) >= PickRules.MaxMembers)
                {
                    return TypedResults.ValidationProblem(Error("code", $"The group is full: it can have at most {PickRules.MaxMembers} members."));
                }
                if (await GroupCountAsync(db, me, ct) >= PickRules.MaxGroupsEach)
                {
                    return TypedResults.ValidationProblem(Error("code", $"You can be in at most {PickRules.MaxGroupsEach} groups."));
                }
                db.GroupMembers.Add(new WatchGroupMember { GroupId = groupId, UserId = me, JoinedAtUtc = now });
                joins = true;
            }
        }

        foreach (var (follower, followee) in new[] { (me, invite.FromUserId), (invite.FromUserId, me) })
        {
            if (await db.Follows.FindAsync([follower, followee], ct) is { } follow)
            {
                follow.Approved = true;
            }
            else
            {
                db.Follows.Add(new UserFollow { FollowerId = follower, FolloweeId = followee, CreatedAtUtc = now });
            }
        }

        // Someone already in the group, following a link to it again, takes nobody's place.
        if (invite.GroupId is null || joins)
        {
            invite.UsesLeft--;
        }
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new AcceptedInviteDto(invite.FromUserId, invite.GroupId));
    }

    // ---- Groups ----

    private static async Task<Ok<List<GroupSummaryDto>>> GetGroupsAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        var mine = db.GroupMembers.Where(m => m.UserId == me).Select(m => m.GroupId);
        await CloseDueAsync(db, r => mine.Contains(r.GroupId), time, outbox, ct);
        var groups = await db.Groups.AsNoTracking().Where(g => mine.Contains(g.Id))
            .OrderBy(g => g.Name)
            .Select(g => new GroupSummaryDto(g.Id, g.Name,
                db.GroupMembers.Count(m => m.GroupId == g.Id),
                db.PickRounds.Where(r => r.GroupId == g.Id && r.ClosedAtUtc == null).Select(r => (Guid?)r.Id).FirstOrDefault()))
            .ToListAsync(ct);
        return TypedResults.Ok(groups);
    }

    private static async Task<Results<Ok<GroupDto>, ValidationProblem>> CreateGroupAsync(
        NewGroup request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60)
        {
            return TypedResults.ValidationProblem(Error("name", "Give the group a name of up to 60 characters."));
        }
        var now = time.GetUtcNow().UtcDateTime;
        var created = await InTransactionAsync(db, async () =>
        {
            await LockMemberAsync(db, me, ct);
            if (await GroupCountAsync(db, me, ct) >= PickRules.MaxGroupsEach)
            {
                return (Guid?)null;
            }
            var group = new WatchGroup { Id = Guid.CreateVersion7(), Name = name, CreatedAtUtc = now };
            db.Groups.Add(group);
            db.GroupMembers.Add(new WatchGroupMember { GroupId = group.Id, UserId = me, JoinedAtUtc = now, MadeIt = true });
            await db.SaveChangesAsync(ct);
            return group.Id;
        }, ct);
        return created is { } id
            ? TypedResults.Ok((await GroupAsync(db, id, me, ct))!)
            : TypedResults.ValidationProblem(Error("name", $"You can be in at most {PickRules.MaxGroupsEach} groups."));
    }

    /// <summary>
    /// Puts a friend of the caller's in the group, without an invite link. Someone who isn't their friend reads as
    /// nobody, as a group the caller isn't in does.
    /// </summary>
    private static async Task<Results<Ok<GroupDto>, NotFound, ValidationProblem, Conflict>> AddMemberAsync(
        Guid groupId, NewMember request, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        try
        {
            var answer = await InTransactionAsync(db, () => AddAsync(db, groupId, me, request.UserId, time.GetUtcNow().UtcDateTime, outbox, ct), ct);
            await outbox.PublishAddedAsync(ct);
            return answer;
        }
        catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
        {
            // Added twice at once: they are in.
            return TypedResults.Conflict();
        }
    }

    /// <summary>
    /// The adding itself, in a transaction. A friend who has blocked, or been blocked by, someone in the group reads
    /// as nobody too: saying more would tell the caller of a block that isn't theirs.
    /// </summary>
    private static async Task<Results<Ok<GroupDto>, NotFound, ValidationProblem, Conflict>> AddAsync(
        SocialContext db, Guid groupId, string me, string? userId, DateTime now, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        if (userId is not { Length: > 0 } friend || friend == me || !await IsMemberAsync(db, groupId, me, ct)
            || await db.Follows.CountAsync(f => f.Approved && ((f.FollowerId == me && f.FolloweeId == friend) || (f.FollowerId == friend && f.FolloweeId == me)), ct) < 2)
        {
            return TypedResults.NotFound();
        }
        await LockGroupAsync(db, groupId, ct);
        await LockMemberAsync(db, friend, ct);
        if (await IsMemberAsync(db, groupId, friend, ct))
        {
            return TypedResults.Ok((await GroupAsync(db, groupId, me, ct))!);
        }
        if (await BlockedWithAMemberAsync(db, groupId, friend, ct))
        {
            return TypedResults.NotFound();
        }
        if (await MemberCountAsync(db, groupId, ct) >= PickRules.MaxMembers)
        {
            return TypedResults.ValidationProblem(Error("userId", $"The group is full: it can have at most {PickRules.MaxMembers} members."));
        }
        if (await GroupCountAsync(db, friend, ct) >= PickRules.MaxGroupsEach)
        {
            return TypedResults.ValidationProblem(Error("userId", $"They are in {PickRules.MaxGroupsEach} groups already, which is the most anyone can be in."));
        }
        var group = await GroupNameAsync(db, groupId, ct);
        db.GroupMembers.Add(new WatchGroupMember { GroupId = groupId, UserId = friend, JoinedAtUtc = now });
        outbox.Add(new GroupNewsIntegrationEvent(friend, groupId, group, GroupNewsIntegrationEvent.Added, await NameAsync(db, me, ct)));
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await GroupAsync(db, groupId, me, ct))!);
    }

    internal static async Task<string> NameAsync(SocialContext db, string userId, CancellationToken ct) =>
        await db.Profiles.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.DisplayName).SingleOrDefaultAsync(ct) ?? "Someone";

    private static async Task<Results<Ok<GroupDto>, NotFound>> GetGroupAsync(Guid groupId, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (!await IsMemberAsync(db, groupId, me, ct))
        {
            return TypedResults.NotFound();
        }
        await CloseDueAsync(db, r => r.GroupId == groupId, time, outbox, ct);
        return await GroupAsync(db, groupId, me, ct) is { } group ? TypedResults.Ok(group) : TypedResults.NotFound();
    }

    private static async Task<GroupDto?> GroupAsync(SocialContext db, Guid groupId, string me, CancellationToken ct)
    {
        if (await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct) is not { } group)
        {
            return null;
        }
        var members = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId).OrderBy(m => m.JoinedAtUtc).Select(m => m.UserId).ToListAsync(ct);
        var profiles = await db.Profiles.AsNoTracking().Where(p => members.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, ct);
        var rounds = await db.PickRounds.AsNoTracking().Where(r => r.GroupId == groupId).OrderByDescending(r => r.OpenedAtUtc).Take(PastPicks + 1).ToListAsync(ct);
        var showIds = rounds.Where(r => r.WinnerShowId != null).Select(r => r.WinnerShowId!.Value).ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => showIds.Contains(s.ShowId)).ToDictionaryAsync(s => s.ShowId, ct);

        return new GroupDto(group.Id, group.Name,
            members.Select(id => new GroupMemberDto(id, profiles.GetValueOrDefault(id)?.DisplayName ?? "Someone", profiles.GetValueOrDefault(id)?.Avatar, id == me)).ToList(),
            rounds.FirstOrDefault(r => r.ClosedAtUtc is null)?.Id,
            rounds.Where(r => r.ClosedAtUtc is not null).Take(PastPicks)
                .Select(r =>
                {
                    var show = r.WinnerShowId is { } id ? shows.GetValueOrDefault(id) : null;
                    return new PastPickDto(r.Id, r.WinnerShowId, show?.Title, show?.PosterUrl, r.ClosedAtUtc!.Value);
                }).ToList(),
            PickRules.MaxMembers);
    }

    private static async Task<Results<NoContent, NotFound>> LeaveAsync(
        Guid groupId, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct) =>
        await LeaveGroupAsync(db, groupId, SocialApi.UserId(user), time, outbox, ct) ? TypedResults.NoContent() : TypedResults.NotFound();

    /// <summary>
    /// Takes a member out of a group; false when they weren't in it. Their votes in its open round and their invites
    /// to it go with them, and what they suggested stays for the others. The round isn't left waiting for someone
    /// who has gone: it ends there and then if those who remain have all voted.
    /// </summary>
    /// <remarks>
    /// Leaving is all or nothing (in the caller's transaction when there is one, else one of its own): a request cut
    /// short can't leave someone out of the group with their votes and their part in its leagues still there, and
    /// no way to leave again. Ending the round comes after, since it sends its news as it saves.
    /// </remarks>
    internal static async Task<bool> LeaveGroupAsync(SocialContext db, Guid groupId, string userId, TimeProvider time, IIntegrationEventOutbox? outbox, CancellationToken ct)
    {
        var left = await InTransactionAsync(db, () => TakeOutAsync(db, groupId, userId, ct), ct);
        if (left)
        {
            await SettleAsync(db, [groupId], time, outbox, ct);
        }
        return left;
    }

    private static async Task<bool> TakeOutAsync(SocialContext db, Guid groupId, string userId, CancellationToken ct)
    {
        if (await db.GroupMembers.Where(m => m.GroupId == groupId && m.UserId == userId).ExecuteDeleteAsync(ct) == 0)
        {
            return false;
        }
        var open = db.PickRounds.Where(r => r.GroupId == groupId && r.ClosedAtUtc == null).Select(r => r.Id);
        await db.PickVotes.Where(v => v.UserId == userId && open.Contains(v.RoundId)).ExecuteDeleteAsync(ct);
        await db.PickPasses.Where(p => p.UserId == userId && open.Contains(p.RoundId)).ExecuteDeleteAsync(ct);
        await db.GroupInvites.Where(i => i.FromUserId == userId && i.GroupId == groupId).ExecuteDeleteAsync(ct);
        // Their part in the group's leagues goes with them: a league's players are members of its group.
        await PredictionsApi.RemovePlayerAsync(db, userId, db.PredictionLeagues.Where(l => l.GroupId == groupId).Select(l => l.Id), ct);
        await RemoveEmptyGroupsAsync(db, [groupId], ct);
        return true;
    }

    /// <summary>
    /// Parts the two of a block in every group they share: a group shows its members each other's names, suggestions
    /// and votes, so they can't stay in one. In a group the one who blocks made, the blocked member goes, as if they
    /// had left. In any other it is the one who blocks who leaves: only whoever made a group can put a member out of
    /// it this way.
    /// </summary>
    internal static async Task PartAsync(SocialContext db, string blocker, string blocked, TimeProvider time, IIntegrationEventOutbox? outbox, CancellationToken ct)
    {
        var shared = await db.GroupMembers.Where(m => m.UserId == blocker && db.GroupMembers.Any(o => o.GroupId == m.GroupId && o.UserId == blocked))
            .Select(m => new { m.GroupId, m.MadeIt }).ToListAsync(ct);
        foreach (var group in shared)
        {
            await LeaveGroupAsync(db, group.GroupId, group.MadeIt ? blocked : blocker, time, outbox, ct);
        }
    }

    /// <summary>
    /// Ends the open rounds of these groups that are settled as they now stand (<see cref="PickRules.Settled"/>):
    /// asked after someone has left, whose vote may have been the one the round was waiting for.
    /// </summary>
    internal static async Task SettleAsync(SocialContext db, IReadOnlyCollection<Guid> groups, TimeProvider time, IIntegrationEventOutbox? outbox, CancellationToken ct)
    {
        foreach (var round in await db.PickRounds.AsNoTracking().Where(r => groups.Contains(r.GroupId) && r.ClosedAtUtc == null).ToListAsync(ct))
        {
            if (IsSettled(await FactsAsync(db, round, forIdeas: false, ct)))
            {
                await CloseAsync(db, round.Id, time, outbox, ct);
            }
        }
    }

    /// <summary>
    /// Who the round isn't waiting on for a suggestion: they made one, or passed.
    /// </summary>
    private static HashSet<string> HadTheirSay(Facts facts) =>
        [.. facts.Suggestions.Where(s => s.SuggestedByUserId != null).Select(s => s.SuggestedByUserId!), .. facts.Passed];

    private static bool IsSettled(Facts facts) => PickRules.Settled(facts.Members,
        facts.Suggestions.Select(s => s.ShowId).ToList(),
        HadTheirSay(facts),
        facts.Votes.Select(v => (v.UserId, v.ShowId)));

    /// <summary>
    /// Deletes the groups nobody is in any more, with their rounds, leagues and invites. The same done twice changes nothing
    /// more.
    /// </summary>
    /// <param name="left">The groups someone just left, which are the only ones that can have emptied.</param>
    internal static async Task RemoveEmptyGroupsAsync(SocialContext db, IReadOnlyCollection<Guid> left, CancellationToken ct)
    {
        var empty = await db.Groups.Where(g => left.Contains(g.Id) && !db.GroupMembers.Any(m => m.GroupId == g.Id)).Select(g => g.Id).ToListAsync(ct);
        if (empty.Count == 0)
        {
            return;
        }
        var rounds = db.PickRounds.Where(r => empty.Contains(r.GroupId)).Select(r => r.Id);
        await db.PickVotes.Where(v => rounds.Contains(v.RoundId)).ExecuteDeleteAsync(ct);
        await db.PickPasses.Where(p => rounds.Contains(p.RoundId)).ExecuteDeleteAsync(ct);
        await db.PickSuggestions.Where(s => rounds.Contains(s.RoundId)).ExecuteDeleteAsync(ct);
        await db.PickRounds.Where(r => empty.Contains(r.GroupId)).ExecuteDeleteAsync(ct);
        var leagues = db.PredictionLeagues.Where(l => empty.Contains(l.GroupId)).Select(l => l.Id);
        await db.AnswerVotes.Where(v => leagues.Contains(v.LeagueId)).ExecuteDeleteAsync(ct);
        await db.Predictions.Where(p => leagues.Contains(p.LeagueId)).ExecuteDeleteAsync(ct);
        await db.PredictionPlayers.Where(p => leagues.Contains(p.LeagueId)).ExecuteDeleteAsync(ct);
        await db.PredictionQuestions.Where(q => leagues.Contains(q.LeagueId)).ExecuteDeleteAsync(ct);
        await db.PredictionLeagues.Where(l => empty.Contains(l.GroupId)).ExecuteDeleteAsync(ct);
        await db.GroupInvites.Where(i => i.GroupId != null && empty.Contains(i.GroupId.Value)).ExecuteDeleteAsync(ct);
        // Only while still empty: someone may have joined by a link since.
        await db.Groups.Where(g => empty.Contains(g.Id) && !db.GroupMembers.Any(m => m.GroupId == g.Id)).ExecuteDeleteAsync(ct);
    }

    // ---- Rounds ----

    private static async Task<Results<Ok<RoundDto>, NotFound, ValidationProblem, Conflict>> OpenRoundAsync(
        Guid groupId, NewRound request, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (!await IsMemberAsync(db, groupId, me, ct))
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow().UtcDateTime;
        if (await MemberCountAsync(db, groupId, ct) < PickRules.MinMembersToPick)
        {
            return TypedResults.ValidationProblem(Error("groupId", "Invite someone first: a pick needs at least two people."));
        }
        if (request.ClosesInDays is { } days && (days < 1 || days > LongestRound.Days))
        {
            return TypedResults.ValidationProblem(Error("closesInDays", "A round can stay open for 1 to 30 days."));
        }
        // Days are counted from this clock, so a device whose own is wrong still gets the round it asked for.
        var closes = request.ClosesInDays is { } inDays ? now.AddDays(inDays) : (DateTime?)null;
        await CloseDueAsync(db, r => r.GroupId == groupId, time, outbox, ct);

        var round = new PickRound { Id = Guid.CreateVersion7(), GroupId = groupId, OpenedByUserId = me, OpenedAtUtc = now, ClosesAtUtc = closes };
        db.PickRounds.Add(round);
        // The others are told a round is on, in the same save as the round.
        var others = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId && m.UserId != me).Select(m => m.UserId).ToListAsync(ct);
        var groupName = await GroupNameAsync(db, groupId, ct);
        var opener = await NameAsync(db, me, ct);
        foreach (var member in others)
        {
            outbox.Add(new GroupNewsIntegrationEvent(member, groupId, groupName, GroupNewsIntegrationEvent.RoundOpened, opener));
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
        {
            // The group has a round open already (the index allows one).
            return TypedResults.Conflict();
        }
        await outbox.PublishAddedAsync(ct);
        return TypedResults.Ok(await RoundAsync(db, round, me, ct));
    }

    /// <summary>
    /// The round, if the caller is in its group.
    /// </summary>
    private static async Task<PickRound?> RoundOfMineAsync(SocialContext db, Guid roundId, string me, CancellationToken ct) =>
        await db.PickRounds.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roundId, ct) is { } round && await IsMemberAsync(db, round.GroupId, me, ct)
            ? round
            : null;

    private static async Task<Results<Ok<RoundDto>, NotFound>> GetRoundAsync(Guid roundId, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await RoundOfMineAsync(db, roundId, me, ct) is not { } round)
        {
            return TypedResults.NotFound();
        }
        if (round.ClosedAtUtc is null && PickRules.Due(round.ClosesAtUtc, time.GetUtcNow().UtcDateTime))
        {
            return TypedResults.Ok((await ClosedRoundAsync(db, roundId, me, time, outbox, ct))!);
        }
        return TypedResults.Ok(await RoundAsync(db, round, me, ct));
    }

    private static async Task<Results<Ok<RoundDto>, NotFound, ValidationProblem, Conflict>> SuggestAsync(
        Guid roundId, NewSuggestion request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await RoundOfMineAsync(db, roundId, me, ct) is not { } round)
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow().UtcDateTime;
        if (IsOver(round, now))
        {
            return TypedResults.Conflict();
        }
        if (!await db.Shows.AnyAsync(s => s.ShowId == request.ShowId, ct))
        {
            return TypedResults.ValidationProblem(Error("showId", "That show isn't known here yet."));
        }
        if (!await db.PickSuggestions.AnyAsync(s => s.RoundId == roundId && s.ShowId == request.ShowId, ct))
        {
            if (await db.PickSuggestions.CountAsync(s => s.RoundId == roundId && s.SuggestedByUserId == me, ct) >= PickRules.MaxSuggestionsEach)
            {
                return TypedResults.ValidationProblem(Error("showId", $"You can suggest up to {PickRules.MaxSuggestionsEach} shows a round."));
            }
            db.PickSuggestions.Add(new PickSuggestion { RoundId = roundId, ShowId = request.ShowId, SuggestedByUserId = me, SuggestedAtUtc = now });
            // Suggesting it is a yes to it.
            db.PickVotes.Add(new PickVote { RoundId = roundId, ShowId = request.ShowId, UserId = me, Value = PickRules.Yes, VotedAtUtc = now });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
            {
                // Someone suggested the same show at the same moment: it is suggested, which is what was asked.
                db.ChangeTracker.Clear();
            }
        }
        return TypedResults.Ok(await RoundAsync(db, round, me, ct));
    }

    private static async Task<Results<Ok<RoundDto>, NotFound, ValidationProblem, Conflict>> VoteAsync(
        Guid roundId, VoteRequest request, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await RoundOfMineAsync(db, roundId, me, ct) is not { } round)
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow().UtcDateTime;
        if (IsOver(round, now))
        {
            return TypedResults.Conflict();
        }
        if (PickRules.Value(request.Value) is not { } value)
        {
            return TypedResults.ValidationProblem(Error("value", "Vote yes, maybe or no."));
        }
        if (!await db.PickSuggestions.AnyAsync(s => s.RoundId == roundId && s.ShowId == request.ShowId, ct))
        {
            return TypedResults.ValidationProblem(Error("showId", "That show isn't suggested in this round."));
        }

        if (await db.PickVotes.FindAsync([roundId, request.ShowId, me], ct) is { } vote)
        {
            vote.Value = value;
            vote.VotedAtUtc = now;
        }
        else
        {
            db.PickVotes.Add(new PickVote { RoundId = roundId, ShowId = request.ShowId, UserId = me, Value = value, VotedAtUtc = now });
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
        {
            // The same vote sent twice at once: one of them is in.
            db.ChangeTracker.Clear();
        }

        // Read once: the same facts say whether the round is over and, when it isn't, what it looks like now.
        var facts = await FactsAsync(db, round, forIdeas: true, ct);
        if (IsSettled(facts))
        {
            return TypedResults.Ok((await ClosedRoundAsync(db, roundId, me, time, outbox, ct))!);
        }
        return TypedResults.Ok(await RoundAsync(db, round, me, ct, facts));
    }

    /// <summary>
    /// The caller has nothing to suggest this round, so it needn't wait for them: with everyone's votes in, that can
    /// be what ends it. Saying so twice, or after suggesting, changes nothing.
    /// </summary>
    private static async Task<Results<Ok<RoundDto>, NotFound, Conflict>> PassAsync(
        Guid roundId, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await RoundOfMineAsync(db, roundId, me, ct) is not { } round)
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow().UtcDateTime;
        if (IsOver(round, now))
        {
            return TypedResults.Conflict();
        }
        if (!await db.PickPasses.AnyAsync(p => p.RoundId == roundId && p.UserId == me, ct))
        {
            db.PickPasses.Add(new PickPass { RoundId = roundId, UserId = me, PassedAtUtc = now });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
            {
                // Said twice at once: it is said.
                db.ChangeTracker.Clear();
            }
        }
        var facts = await FactsAsync(db, round, forIdeas: true, ct);
        if (IsSettled(facts))
        {
            return TypedResults.Ok((await ClosedRoundAsync(db, roundId, me, time, outbox, ct))!);
        }
        return TypedResults.Ok(await RoundAsync(db, round, me, ct, facts));
    }

    private static async Task<Results<Ok<RoundDto>, NotFound>> CloseRoundAsync(Guid roundId, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await RoundOfMineAsync(db, roundId, me, ct) is null)
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok((await ClosedRoundAsync(db, roundId, me, time, outbox, ct))!);
    }

    private sealed record Facts(List<string> Members, List<PickSuggestion> Suggestions, List<PickVote> Votes, List<string> Passed, List<(string UserId, Guid ShowId)> Listed, HashSet<Guid> Started);

    /// <summary>
    /// What the rules go by. Votes are the current members' only. What members follow and have started is read for
    /// those who share their activity, so nothing here says more of a member than their page would. A show the group
    /// picked before counts as on nobody's list: a pick is put on its members' lists, which would otherwise bring it
    /// back as the next round's first idea and favour it in a tie.
    /// </summary>
    /// <param name="forIdeas">For an open round's ideas: everything the sharing members follow, and which shows any
    /// of them has started. Without it only the suggested shows are looked up, which is all ranking goes by.</param>
    private static async Task<Facts> FactsAsync(SocialContext db, PickRound round, bool forIdeas, CancellationToken ct)
    {
        var members = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == round.GroupId).Select(m => m.UserId).ToListAsync(ct);
        var suggestions = await db.PickSuggestions.AsNoTracking().Where(s => s.RoundId == round.Id).ToListAsync(ct);
        var votes = await db.PickVotes.AsNoTracking().Where(v => v.RoundId == round.Id && members.Contains(v.UserId)).ToListAsync(ct);
        var passed = await db.PickPasses.AsNoTracking().Where(p => p.RoundId == round.Id && members.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct);
        var sharing = db.Profiles.Where(p => members.Contains(p.UserId) && p.ShareActivity).Select(p => p.UserId);
        var picked = db.PickRounds.Where(r => r.GroupId == round.GroupId && r.Id != round.Id && r.WinnerShowId != null).Select(r => r.WinnerShowId!.Value);
        var follows = db.UserShows.AsNoTracking().Where(s => s.Followed && sharing.Contains(s.UserId) && !picked.Contains(s.ShowId));
        if (!forIdeas)
        {
            var suggested = suggestions.Select(s => s.ShowId).ToList();
            follows = follows.Where(s => suggested.Contains(s.ShowId));
        }
        var listed = (await follows.Select(s => new { s.UserId, s.ShowId }).ToListAsync(ct)).Select(s => (s.UserId, s.ShowId)).ToList();
        var started = forIdeas
            ? (await db.Watches.AsNoTracking().Where(w => sharing.Contains(w.UserId)).Select(w => w.ShowId).Distinct().ToListAsync(ct)).ToHashSet()
            : [];
        return new Facts(members, suggestions, votes, passed, listed, started);
    }

    private static List<PickRules.Candidate> Ranked(Facts facts)
    {
        var votes = facts.Votes.ToLookup(v => v.ShowId);
        var listedBy = facts.Listed.GroupBy(l => l.ShowId).ToDictionary(g => g.Key, g => g.Count());
        return PickRules.Rank(facts.Suggestions.Select(s => new PickRules.Candidate(s.ShowId,
            votes[s.ShowId].Count(v => v.Value == PickRules.Yes),
            votes[s.ShowId].Count(v => v.Value == PickRules.Maybe),
            votes[s.ShowId].Count(v => v.Value == PickRules.No),
            listedBy.GetValueOrDefault(s.ShowId), s.SuggestedAtUtc)));
    }

    /// <summary>
    /// Closes the round if it is still open, and gives it as it then is.
    /// </summary>
    private static async Task<RoundDto?> ClosedRoundAsync(SocialContext db, Guid roundId, string me, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        await CloseAsync(db, roundId, time, outbox, ct);
        return await db.PickRounds.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roundId, ct) is { } round ? await RoundAsync(db, round, me, ct) : null;
    }

    /// <param name="facts">The round's facts when the caller has just read them (with ideas, for an open round).</param>
    private static async Task<RoundDto> RoundAsync(SocialContext db, PickRound round, string me, CancellationToken ct, Facts? facts = null)
    {
        var open = round.ClosedAtUtc is null;
        facts ??= await FactsAsync(db, round, forIdeas: open, ct);
        var suggested = facts.Suggestions.Select(s => s.ShowId).ToHashSet();
        var ideas = open ? PickRules.Ideas(facts.Listed, facts.Started, suggested) : [];

        var showIds = suggested.Concat(ideas.Select(i => i.ShowId)).ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => showIds.Contains(s.ShowId)).ToDictionaryAsync(s => s.ShowId, ct);
        var suggesters = facts.Suggestions.Where(s => s.SuggestedByUserId != null).Select(s => s.SuggestedByUserId!).Distinct().ToList();
        var names = await db.Profiles.AsNoTracking().Where(p => suggesters.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);
        var by = facts.Suggestions.ToDictionary(s => s.ShowId);
        var mine = facts.Votes.Where(v => v.UserId == me).ToDictionary(v => v.ShowId, v => v.Value);

        var suggestions = Ranked(facts).Select(c =>
        {
            var suggester = by[c.ShowId].SuggestedByUserId;
            return new SuggestionDto(c.ShowId, shows.GetValueOrDefault(c.ShowId)?.Title, shows.GetValueOrDefault(c.ShowId)?.PosterUrl,
                suggester is null ? null : names.GetValueOrDefault(suggester), suggester == me, c.Yes, c.Maybe, c.No,
                mine.TryGetValue(c.ShowId, out var value) ? PickRules.Name(value) : null, c.ListedBy);
        }).ToList();
        var voted = PickRules.VotedOnEverything(facts.Members, suggested, facts.Votes.Select(v => (v.UserId, v.ShowId)));

        return new RoundDto(round.Id, open, round.ClosesAtUtc, round.WinnerShowId, suggestions,
            ideas.Select(i => new IdeaDto(i.ShowId, shows.GetValueOrDefault(i.ShowId)?.Title, shows.GetValueOrDefault(i.ShowId)?.PosterUrl, i.ListedBy)).ToList(),
            facts.Members.Count, voted,
            open ? Math.Max(0, PickRules.MaxSuggestionsEach - facts.Suggestions.Count(s => s.SuggestedByUserId == me)) : 0,
            open ? facts.Members.Except(HadTheirSay(facts)).Count() : 0,
            facts.Passed.Contains(me));
    }

    /// <summary>
    /// Closes the open rounds of these groups whose time has come: up to a hundred at a go, the longest overdue first.
    /// </summary>
    internal static async Task CloseDueAsync(SocialContext db, Expression<Func<PickRound, bool>> ofGroups, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var due = await db.PickRounds.Where(ofGroups).Where(r => r.ClosedAtUtc == null && r.ClosesAtUtc != null && r.ClosesAtUtc <= now)
            .OrderBy(r => r.ClosesAtUtc).Select(r => r.Id).Take(100).ToListAsync(ct);
        foreach (var roundId in due)
        {
            await CloseAsync(db, roundId, time, outbox, ct);
        }
    }

    /// <summary>
    /// Ends the round and names its pick. Each member's news of it goes into the outbox in the same save, so a round
    /// is never closed without it or told of twice; of two people closing at once, one does and the other finds it done.
    /// </summary>
    /// <param name="outbox">The request's outbox, which sends the news as soon as it is saved; null from an event
    /// handler, whose news the background publisher sends.</param>
    private static async Task CloseAsync(SocialContext db, Guid roundId, TimeProvider time, IIntegrationEventOutbox? outbox, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        if (await db.PickRounds.SingleOrDefaultAsync(r => r.Id == roundId, ct) is not { ClosedAtUtc: null } round)
        {
            return;
        }
        var facts = await FactsAsync(db, round, forIdeas: false, ct);
        round.ClosedAtUtc = time.GetUtcNow().UtcDateTime;
        round.WinnerShowId = PickRules.Winner(Ranked(facts));
        if (round.WinnerShowId is { } winner)
        {
            var title = await db.Shows.AsNoTracking().Where(s => s.ShowId == winner).Select(s => s.Title).SingleOrDefaultAsync(ct) ?? "A show";
            var group = await GroupNameAsync(db, round.GroupId, ct);
            var against = facts.Votes.Where(v => v.ShowId == winner && v.Value == PickRules.No).Select(v => v.UserId).ToHashSet();
            foreach (var member in facts.Members)
            {
                var told = new GroupPickDecidedIntegrationEvent(member, round.Id, round.GroupId, group, winner, title, against.Contains(member));
                if (outbox is null)
                {
                    db.IntegrationEventLogs.Add(IntegrationEventLogEntry.For(told, time));
                }
                else
                {
                    outbox.Add(told);
                }
            }
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Closed by someone else between the read and the save: theirs stands.
        }
        db.ChangeTracker.Clear();
        // Sent now, so the pick is on members' lists and in their inboxes within a moment; left to the background
        // publisher (which waits half a minute) only where there is no outbox to hand, or the sending fails.
        if (outbox is not null)
        {
            await outbox.PublishAddedAsync(ct);
        }
    }
}
