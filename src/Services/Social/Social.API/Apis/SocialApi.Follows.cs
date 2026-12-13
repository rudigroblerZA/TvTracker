using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker;
using TvTracker.Persistence;

namespace Social.API.Apis;

// Who follows whom: follow requests, following and unfollowing, blocks, and a person's followers and following.
public static partial class SocialApi
{
    private static async Task<Ok<List<PersonDto>>> GetRequestsAsync(ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var me = UserId(user);
        var ids = await db.Follows.Where(f => f.FolloweeId == me && !f.Approved).OrderByDescending(f => f.CreatedAtUtc)
            .Select(f => f.FollowerId).ToListAsync(ct);
        return TypedResults.Ok(await PeopleAsync(db, me, ids, ct));
    }

    private static async Task<Results<NoContent, NotFound>> ApproveAsync(string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var updated = await db.Follows.Where(f => f.FollowerId == userId && f.FolloweeId == UserId(user) && !f.Approved)
            .ExecuteUpdateAsync(f => f.SetProperty(x => x.Approved, true), ct);
        return updated > 0 ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    private static async Task<NoContent> DeclineAsync(string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        await db.Follows.Where(f => f.FollowerId == userId && f.FolloweeId == UserId(user) && !f.Approved).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Following a private profile makes a request. Someone blocked either way can't follow (404, as if absent).
    /// </summary>
    private static async Task<Results<Ok<FollowStateDto>, NotFound, ValidationProblem>> FollowAsync(
        string userId, ClaimsPrincipal user, SocialContext db, TimeProvider time, Branding brand, CancellationToken ct)
    {
        var me = UserId(user);
        if (userId == me)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["You can't follow yourself."] });
        }

        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, ct);
        if (!(await Visibility.AccessAsync(db, me, profile, ct)).Exists)
        {
            return TypedResults.NotFound();
        }

        await EnsureProfileAsync(user, db, time, brand, ct);
        var follow = await db.Follows.FindAsync([me, userId], ct);
        if (follow is null)
        {
            follow = new UserFollow { FollowerId = me, FolloweeId = userId, CreatedAtUtc = time.GetUtcNow().UtcDateTime, Approved = !profile!.Private };
            db.Follows.Add(follow);
            await db.SaveChangesAsync(ct);
        }
        return TypedResults.Ok(new FollowStateDto(follow.Approved, !follow.Approved));
    }

    /// <summary>
    /// Also withdraws a request that's still waiting.
    /// </summary>
    private static async Task<NoContent> UnfollowAsync(string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var me = UserId(user);
        await db.Follows.Where(f => f.FollowerId == me && f.FolloweeId == userId).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Blocking ends any follow between the two, either way, and requests too.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> BlockAsync(
        string userId, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = UserId(user);
        if (userId == me)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["You can't block yourself."] });
        }
        if (!await db.Profiles.AnyAsync(p => p.UserId == userId, ct))
        {
            return TypedResults.NotFound();
        }

        await db.Follows.Where(f => (f.FollowerId == me && f.FolloweeId == userId) || (f.FollowerId == userId && f.FolloweeId == me))
            .ExecuteDeleteAsync(ct);
        if (await db.Blocks.FindAsync([me, userId], ct) is null)
        {
            db.Blocks.Add(new UserBlock { BlockerId = me, BlockedId = userId, CreatedAtUtc = time.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync(ct);
        }
        // A group shows its members each other's names, suggestions and votes, so the two can't stay in one. In a
        // group the one who blocks made, the blocked member goes, as if they had left. In any other it is the one who
        // blocks who leaves: only whoever made a group can put a member out of it this way.
        var shared = await db.GroupMembers.Where(m => m.UserId == me && db.GroupMembers.Any(o => o.GroupId == m.GroupId && o.UserId == userId))
            .Select(m => new { m.GroupId, m.MadeIt }).ToListAsync(ct);
        foreach (var group in shared)
        {
            await GroupsApi.LeaveGroupAsync(db, group.GroupId, group.MadeIt ? userId : me, time, outbox, ct);
        }
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> UnblockAsync(string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        await db.Blocks.Where(b => b.BlockerId == UserId(user) && b.BlockedId == userId).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<List<PersonDto>>> GetBlocksAsync(ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var me = UserId(user);
        var ids = await db.Blocks.Where(b => b.BlockerId == me).OrderByDescending(b => b.CreatedAtUtc).Select(b => b.BlockedId).ToListAsync(ct);
        return TypedResults.Ok(await PeopleAsync(db, me, ids, ct, includeBlocked: true));
    }

    private static Task<Results<Ok<List<PersonDto>>, NotFound>> GetFollowersAsync(string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct) =>
        ConnectionsAsync(userId, user, db, followers: true, ct);

    private static Task<Results<Ok<List<PersonDto>>, NotFound>> GetFollowingAsync(string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct) =>
        ConnectionsAsync(userId, user, db, followers: false, ct);

    /// <summary>
    /// Approved follows only. A private profile's connections are for its approved followers.
    /// </summary>
    private static async Task<Results<Ok<List<PersonDto>>, NotFound>> ConnectionsAsync(
        string userId, ClaimsPrincipal user, SocialContext db, bool followers, CancellationToken ct)
    {
        var me = UserId(user);
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, ct);
        var access = await Visibility.AccessAsync(db, me, profile, ct);
        if (!access.Exists)
        {
            return TypedResults.NotFound();
        }
        if (!access.Profile)
        {
            return TypedResults.Ok(new List<PersonDto>());
        }

        var follows = db.Follows.Where(f => f.Approved);
        var ids = followers
            ? await follows.Where(f => f.FolloweeId == userId).OrderByDescending(f => f.CreatedAtUtc).Select(f => f.FollowerId).ToListAsync(ct)
            : await follows.Where(f => f.FollowerId == userId).OrderByDescending(f => f.CreatedAtUtc).Select(f => f.FolloweeId).ToListAsync(ct);
        return TypedResults.Ok(await PeopleAsync(db, me, ids, ct));
    }
}
