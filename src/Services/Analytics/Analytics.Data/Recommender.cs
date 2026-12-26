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

        // The provider's similar shows, all of them, then the best-known shows sharing a genre: the same ones each
        // time, whatever order the database happens to read them in.
        var similarIds = target.SimilarShowIds;
        var genres = target.Genres;
        var candidates = await db.Shows.AsNoTracking().Where(s => similarIds.Contains(s.ShowId)).ToListAsync(ct);
        candidates.AddRange(await db.Shows.AsNoTracking()
            .Where(s => !similarIds.Contains(s.ShowId) && s.Genres.Any(g => genres.Contains(g)))
            .OrderByDescending(s => s.Popularity).ThenBy(s => s.ShowId)
            .Take(Math.Max(0, MaxCandidates - candidates.Count))
            .ToListAsync(ct));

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
    public async Task<List<ScoredShow>> ForMemberAsync(string userId, int limit, CancellationToken ct) =>
        await ForMemberAsync(userId, await EveryShowAsync(ct), limit, ct);

    /// <summary>
    /// Every show with its DNA and nanogenres: the part of a member's picks that isn't about the member, and the
    /// bulk of the reading.
    /// </summary>
    public async Task<EveryShow> EveryShowAsync(CancellationToken ct) =>
        new(await db.Shows.AsNoTracking().ToListAsync(ct), await ExtrasAsync(null, ct));

    /// <summary>
    /// A member's picks from shows already read (<see cref="EveryShowAsync"/>): only what is theirs is read here.
    /// </summary>
    public async Task<List<ScoredShow>> ForMemberAsync(string userId, EveryShow all, int limit, CancellationToken ct)
    {
        var signals = await SignalsAsync(userId, ct);
        var dismissed = (await db.Dismissals.AsNoTracking().Where(d => d.UserId == userId).Select(d => d.ShowId).ToListAsync(ct)).ToHashSet();
        var coFollows = await CoFollowCountsAsync(userId, ForYou.Engaged(signals), ct);

        return ForYou.Pick(signals, all.Shows, dismissed, coFollows, all.Extras, limit);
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
/// Every show, with what sits beside them for matching.
/// </summary>
public sealed record EveryShow(List<ShowCopy> Shows, ShowExtras Extras);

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
    /// The member's stored list, best first; empty for one who has none.
    /// </summary>
    public Task<List<UserRecommendation>> GetAsync(string userId, CancellationToken ct) =>
        db.UserRecommendations.AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderBy(r => r.Rank)
            .ToListAsync(ct);

    /// <summary>
    /// Records that the member isn't interested in a show: it leaves their stored list at once, and the list is due
    /// to be worked out again. Dismissing it twice, even at the same moment, is dismissing it once. Nothing is
    /// written for a member whose deletion is on record. One transaction under the member's lock, as
    /// <see cref="RebuildAsync"/> is.
    /// </summary>
    public Task DismissAsync(string userId, Guid showId, CancellationToken ct) =>
        ChangeDismissalsAsync(userId, async now =>
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO recommendation_dismissals ("UserId", "ShowId", "DismissedAtUtc") VALUES ({userId}, {showId}, {now.UtcDateTime})
                ON CONFLICT DO NOTHING;
                """, ct);
            await db.UserRecommendations.Where(r => r.UserId == userId && r.ShowId == showId).ExecuteDeleteAsync(ct);
        }, ct);

    /// <summary>
    /// Takes a dismissal back; the show can be picked again when the list is next worked out.
    /// </summary>
    public Task UndismissAsync(string userId, Guid showId, CancellationToken ct) =>
        ChangeDismissalsAsync(userId, _ => db.Dismissals.Where(d => d.UserId == userId && d.ShowId == showId).ExecuteDeleteAsync(ct), ct);

    /// <summary>
    /// A change a member made to their dismissals, with their list marked due.
    /// </summary>
    private async Task ChangeDismissalsAsync(string userId, Func<DateTimeOffset, Task> change, CancellationToken ct) =>
        await UnlessErasedAsync(userId, false, async () =>
        {
            var now = time.GetUtcNow();
            await change(now);
            await db.MarkRecommendationsDueAsync(userId, now, ct);
            return true;
        }, ct);

    /// <summary>
    /// A change to what is held about a member, in one transaction under their lock; not made, with
    /// <paramref name="erased"/> for an answer, when their deletion is on record. The lock makes sure of that: the
    /// deletion waits for this, or this sees it.
    /// </summary>
    private Task<T> UnlessErasedAsync<T>(string userId, T erased, Func<Task<T>> change, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await db.IsErasedAsync(userId, ct))
            {
                return erased;
            }

            var result = await change();
            await transaction.CommitAsync(ct);
            return result;
        });

    /// <summary>
    /// A member's first list, for the request that found none. The member is marked due before the shows are read
    /// and the mark taken away after only if nothing marked them again meanwhile: a show's DNA or nanogenres changing
    /// while this works (<see cref="RecommendationsDueExtensions.MarkAllRecommendationsDueAsync"/>) finds no stored
    /// list to mark, only this, and the worker then works the list out again from what changed.
    /// </summary>
    public async Task<List<UserRecommendation>> BuildFirstAsync(string userId, CancellationToken ct)
    {
        if (await db.IsErasedAsync(userId, ct))
        {
            return [];
        }

        var at = time.GetUtcNow().UtcDateTime;
        var version = (await db.Database.SqlQuery<int>($"""
            INSERT INTO recommendations_due ("UserId", "MarkedAtUtc", "Version") VALUES ({userId}, {at}, 0)
            ON CONFLICT ("UserId") DO UPDATE SET "Version" = recommendations_due."Version" + 1
            RETURNING "Version"
            """).ToListAsync(ct))[0];

        var rows = await RebuildAsync(userId, ct);
        await db.RecommendationsDue.Where(d => d.UserId == userId && d.Version == version).ExecuteDeleteAsync(ct);
        return rows;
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
        // Asked first, so nothing is read for a member who is gone. The lock is let go with the answer: the one that
        // counts is asked again below, and kept.
        if (await db.IsErasedAsync(userId, ct))
        {
            return [];
        }

        // Before the lock: the shows aren't the member's, and reading them all is most of the work. Nothing else
        // about the member waits for it.
        var all = await recommender.EveryShowAsync(ct);

        return await UnlessErasedAsync(userId, [], async () =>
        {
            // Under the lock, so what the member dismisses meanwhile waits and takes its show off the list after.
            var picks = await recommender.ForMemberAsync(userId, all, ListSize, ct);
            var now = time.GetUtcNow().UtcDateTime;
            await db.UserRecommendations.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);

            var rows = picks.Select((p, i) => new UserRecommendation
            {
                UserId = userId,
                ShowId = p.ShowId,
                Rank = i,
                Score = p.Score,
                Reason = p.Reason,
                ComputedAtUtc = now,
                RulesVersion = ForYou.RulesVersion
            }).ToList();

            db.UserRecommendations.AddRange(rows);
            await db.SaveChangesAsync(ct);
            return rows;
        }, ct);
    }
}

public static class RecommendationsDueExtensions
{
    /// <summary>
    /// Marks the member's list to be worked out again. A member already waiting keeps their place, and their row's
    /// version goes up. That update is what makes the worker wait: it holds the row until the caller's transaction
    /// ends, so the worker can't take the mark away while the change that made it isn't yet there to be read, and
    /// once it can, it finds a version it didn't work from and leaves the mark. One statement, so two events about a
    /// member applied at the same moment don't collide; in a handler's <c>apply</c> it is part of that transaction.
    /// </summary>
    public static Task MarkRecommendationsDueAsync(this AnalyticsContext db, string userId, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO recommendations_due ("UserId", "MarkedAtUtc", "Version") VALUES ({userId}, {at.UtcDateTime}, 0)
            ON CONFLICT ("UserId") DO UPDATE SET "Version" = recommendations_due."Version" + 1;
            """, ct);

    /// <summary>
    /// Marks every stored list, and every member already marked (one whose first list is being worked out has no
    /// stored list yet: <see cref="RecommendationStore.BuildFirstAsync"/>): any member's picks can depend on any
    /// show's DNA or nanogenres. A member with no list yet gets theirs worked out when they first ask.
    /// </summary>
    public static Task MarkAllRecommendationsDueAsync(this AnalyticsContext db, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO recommendations_due ("UserId", "MarkedAtUtc", "Version")
            SELECT "UserId", {at.UtcDateTime}, 0 FROM user_recommendations
            UNION SELECT "UserId", {at.UtcDateTime}, 0 FROM recommendations_due
            ON CONFLICT ("UserId") DO UPDATE SET "Version" = recommendations_due."Version" + 1;
            """, ct);

    /// <summary>
    /// Marks the stored lists that older rules made (<see cref="ForYou.RulesVersion"/>). Returns how many.
    /// </summary>
    public static Task<int> MarkOutdatedRecommendationsDueAsync(this AnalyticsContext db, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO recommendations_due ("UserId", "MarkedAtUtc", "Version")
            SELECT DISTINCT "UserId", {at.UtcDateTime}, 0 FROM user_recommendations WHERE "RulesVersion" < {ForYou.RulesVersion}
            ON CONFLICT ("UserId") DO UPDATE SET "Version" = recommendations_due."Version" + 1;
            """, ct);
}
