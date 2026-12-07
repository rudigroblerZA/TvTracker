using System.Security.Claims;
using Analytics.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using TvTracker;

namespace Analytics.API.Apis;

/// <summary>
/// "It's complicated" (see <see cref="Relationships"/>): the caller's relationship status with each show they follow or
/// have started, computed on request from their own follows, watches and ratings.
/// </summary>
public static class RelationshipsApi
{
    public static void MapRelationshipsApi(this RouteGroupBuilder api) =>
        api.MapGet("/me/relationships", GetAsync).RequireFeature(FeatureFlags.ItsComplicated);

    private static async Task<Ok<RelationshipsDto>> GetAsync(ClaimsPrincipal user, AnalyticsContext db, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow();

        // Watches of regular aired episodes only, as the progress below counts: a special is no episode here, so a
        // show with only specials watched has nothing watched, in the marks as in the count.
        var rows = await db.Watches.AsNoTracking().Where(w => w.UserId == userId)
            .Join(db.Episodes.AsNoTracking().AiredRegular(now), w => w.EpisodeId, e => e.EpisodeId, (w, _) => new { w.ShowId, w.WatchedAtUtc })
            .ToListAsync(ct);
        var follows = await db.Follows.AsNoTracking().Where(f => f.UserId == userId)
            .ToDictionaryAsync(f => f.ShowId, f => f.FollowedAtUtc, ct);
        var stars = await db.ShowRatings.AsNoTracking().Where(r => r.UserId == userId)
            .ToDictionaryAsync(r => r.ShowId, r => r.Stars, ct);
        var progress = await Viewer.ProgressAsync(db, userId, now, null, ct);

        var bulk = ShowFactRules.BulkMarks(rows, r => r.ShowId, r => r.WatchedAtUtc);
        var marks = rows.OrderBy(r => r.WatchedAtUtc).ToLookup(r => r.ShowId, r => r.WatchedAtUtc);
        var ids = marks.Select(m => m.Key).Concat(follows.Keys).Distinct().ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => ids.Contains(s.ShowId)).ToListAsync(ct);

        return TypedResults.Ok(Relationships.Of(shows.Select(s =>
        {
            var seen = progress.GetValueOrDefault(s.ShowId);
            return new ShowHistory(s.ShowId, s.Title, s.PosterUrl, s.HasEnded(), seen?.Aired ?? 0, seen?.Watched ?? 0,
                follows.TryGetValue(s.ShowId, out var followed) ? followed : null,
                stars.TryGetValue(s.ShowId, out var given) ? given : null,
                marks[s.ShowId].ToList(), marks[s.ShowId].Where(at => !bulk.Contains((s.ShowId, at))).ToList());
        }), now.UtcDateTime));
    }
}
