using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Analytics.Data;

/// <summary>
/// Gathers what the engine's recommendations take (<see cref="SimilarShows"/>, <see cref="DnaTwins"/>,
/// <see cref="ForYou"/>) from Analytics' copies, and nothing more: the rules, thresholds and reasons are the engine's.
/// Used by Analytics.API (a show's page, a member's list on first asking) and Analytics.Worker (lists worked out again).
/// </summary>
public sealed class Recommender(AnalyticsContext db)
{
    /// <summary>
    /// How many shows are compared with one for "shows like this": plenty share a genre.
    /// </summary>
    private const int MaxCandidates = 500;

    /// <summary>
    /// Shows like <paramref name="showId"/>, best first; none for a show the copy lacks.
    /// </summary>
    public async Task<List<ScoredShow>> SimilarAsync(Guid showId, int limit, CancellationToken ct)
    {
        if (await db.Shows.AsNoTracking().SingleOrDefaultAsync(s => s.ShowId == showId, ct) is not { } target)
        {
            return [];
        }

        // Shows sharing a genre, plus the provider's similar shows.
        var similarIds = target.SimilarShowIds;
        var genres = target.Genres;
        var candidates = await db.Shows.AsNoTracking()
            .Where(s => similarIds.Contains(s.ShowId) || s.Genres.Any(g => genres.Contains(g)))
            .Take(MaxCandidates)
            .ToListAsync(ct);

        return SimilarShows.Of(target, candidates, await ExtrasAsync(candidates.Select(c => c.ShowId).Append(showId), ct), limit);
    }

    /// <summary>
    /// Shows made like <paramref name="showId"/> but about something else; none when it has no DNA yet.
    /// </summary>
    public async Task<List<DnaTwin>> DnaTwinsAsync(Guid showId, int limit, CancellationToken ct)
    {
        var dna = await db.Dna.AsNoTracking().ToDictionaryAsync(d => d.ShowId, d => d.Traits, ct);
        if (!dna.ContainsKey(showId))
        {
            return [];
        }

        var shows = await db.Shows.AsNoTracking().Where(s => dna.Keys.Contains(s.ShowId)).ToListAsync(ct);
        if (shows.SingleOrDefault(s => s.ShowId == showId) is not { } target)
        {
            return [];
        }

        var nanogenres = await db.Nanogenres.AsNoTracking().ToDictionaryAsync(n => n.ShowId, n => n.Names, ct);
        return DnaTwins.Of(target, shows, new ShowExtras(dna, nanogenres), limit);
    }

    /// <summary>
    /// A member's picks, best first, from what they follow, watched and rated.
    /// </summary>
    public async Task<List<ScoredShow>> ForMemberAsync(string userId, int limit, CancellationToken ct)
    {
        var signals = await SignalsAsync(userId, ct);
        var dismissed = (await db.Dismissals.AsNoTracking().Where(d => d.UserId == userId).Select(d => d.ShowId).ToListAsync(ct)).ToHashSet();
        var shows = await db.Shows.AsNoTracking().ToListAsync(ct);
        var coFollows = await CoFollowCountsAsync(userId, ForYou.Engaged(signals), ct);

        return ForYou.Pick(signals, shows, dismissed, coFollows, await ExtrasAsync(null, ct), limit);
    }

    /// <summary>
    /// One signal per show the member follows, watched an episode of or rated.
    /// </summary>
    private async Task<List<ShowSignal>> SignalsAsync(string userId, CancellationToken ct)
    {
        var followed = (await db.Follows.AsNoTracking().Where(f => f.UserId == userId).Select(f => f.ShowId).ToListAsync(ct)).ToHashSet();
        var watched = await db.Watches.AsNoTracking().Where(w => w.UserId == userId)
            .GroupBy(w => w.ShowId)
            .Select(g => new { ShowId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ShowId, x => x.Count, ct);
        var rated = await db.ShowRatings.AsNoTracking().Where(r => r.UserId == userId).ToDictionaryAsync(r => r.ShowId, r => r.Stars, ct);

        return followed.Concat(watched.Keys).Concat(rated.Keys).Distinct()
            .Select(id => new ShowSignal(id, followed.Contains(id), watched.GetValueOrDefault(id), rated.TryGetValue(id, out var stars) ? stars : null))
            .ToList();
    }

    /// <summary>
    /// For each show: how many other members who follow one of the member's shows follow it.
    /// </summary>
    private async Task<Dictionary<Guid, int>> CoFollowCountsAsync(string userId, HashSet<Guid> myShows, CancellationToken ct)
    {
        if (myShows.Count == 0)
        {
            return [];
        }

        var mine = myShows.ToList();
        var alike = db.Follows.Where(f => f.UserId != userId && mine.Contains(f.ShowId)).Select(f => f.UserId).Distinct();

        return await db.Follows
            .Where(f => !mine.Contains(f.ShowId) && alike.Contains(f.UserId))
            .GroupBy(f => f.ShowId)
            .Select(g => new { ShowId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ShowId, x => x.Count, ct);
    }

    /// <param name="showIds">The shows to load DNA and nanogenres for; null for every show.</param>
    private async Task<ShowExtras> ExtrasAsync(IEnumerable<Guid>? showIds, CancellationToken ct)
    {
        var ids = showIds?.Distinct().ToList();
        return new ShowExtras(
            await db.Dna.AsNoTracking().Where(d => ids == null || ids.Contains(d.ShowId)).ToDictionaryAsync(d => d.ShowId, d => d.Traits, ct),
            await db.Nanogenres.AsNoTracking().Where(n => ids == null || ids.Contains(n.ShowId)).ToDictionaryAsync(n => n.ShowId, n => n.Names, ct));
    }
}

/// <summary>
/// The stored "for you" lists: read, worked out again, and marked as due for it.
/// </summary>
public sealed class RecommendationStore(AnalyticsContext db, Recommender recommender, TimeProvider time)
{
    /// <summary>
    /// How many picks a list holds.
    /// </summary>
    public const int ListSize = 30;

    /// <summary>
    /// The member's list; worked out on the spot for one who has none yet.
    /// </summary>
    public async Task<List<UserRecommendation>> GetOrBuildAsync(string userId, CancellationToken ct)
    {
        var existing = await db.UserRecommendations.AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderBy(r => r.Rank)
            .ToListAsync(ct);

        return existing.Count > 0 ? existing : await RebuildAsync(userId, ct);
    }

    /// <summary>
    /// Works the member's list out and puts it in place of the stored one: the old rows go and the new ones come in
    /// one transaction, under the member's lock. So two of these at once for one member (two first requests, or a
    /// request and the worker's round) take turns instead of adding the same rows twice, and a reader never finds the
    /// list empty in between. Nothing is stored for a member whose deletion is on record, which the same lock makes
    /// sure of: the deletion waits for this, or this sees it.
    /// </summary>
    public async Task<List<UserRecommendation>> RebuildAsync(string userId, CancellationToken ct)
    {
        var picks = await recommender.ForMemberAsync(userId, ListSize, ct);
        var now = time.GetUtcNow().UtcDateTime;

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await db.IsErasedAsync(userId, ct))
            {
                return [];
            }

            await db.UserRecommendations.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);

            var rows = picks.Select((p, i) => new UserRecommendation
            {
                UserId = userId,
                ShowId = p.ShowId,
                Rank = i,
                Score = p.Score,
                Reason = p.Reason,
                ComputedAtUtc = now
            }).ToList();

            db.UserRecommendations.AddRange(rows);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return rows;
        });
    }
}

public static class RecommendationsDueExtensions
{
    /// <summary>
    /// Marks the member's list to be worked out again. A member already waiting keeps their place. One statement that
    /// adds nothing where there is a row, so two events about a member applied at the same moment don't collide; in a
    /// handler's <c>apply</c> it is part of that transaction.
    /// </summary>
    public static Task MarkRecommendationsDueAsync(this AnalyticsContext db, string userId, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO recommendations_due ("UserId", "MarkedAtUtc") VALUES ({userId}, {at.UtcDateTime}) ON CONFLICT DO NOTHING;
            """, ct);

    /// <summary>
    /// Marks every stored list: any member's picks can depend on any show's DNA or nanogenres. A member with no list
    /// yet gets theirs worked out when they first ask.
    /// </summary>
    public static Task MarkAllRecommendationsDueAsync(this AnalyticsContext db, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO recommendations_due ("UserId", "MarkedAtUtc")
            SELECT DISTINCT "UserId", {at.UtcDateTime} FROM user_recommendations
            ON CONFLICT DO NOTHING;
            """, ct);
}
