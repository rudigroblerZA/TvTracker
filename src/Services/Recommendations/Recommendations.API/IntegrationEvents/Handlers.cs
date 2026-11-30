using Microsoft.EntityFrameworkCore;
using Recommendations.API.Services;
using Recommendations.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Recommendations.API.IntegrationEvents;

/// <summary>
/// Keeps show features current from the catalog, and show DNA from Analytics.
/// </summary>
public sealed class ShowFeaturesHandler(RecommendationsContext db, TimeProvider time) :
    IIntegrationEventHandler<ShowAddedIntegrationEvent>,
    IIntegrationEventHandler<ShowUpdatedIntegrationEvent>,
    IIntegrationEventHandler<ShowDnaChangedIntegrationEvent>,
    IIntegrationEventHandler<ShowNanogenresChangedIntegrationEvent>
{
    public async Task HandleAsync(ShowNanogenresChangedIntegrationEvent e, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<ShowFeaturesHandler>(e), async () =>
        {
            var shows = e.Shows.DistinctBy(s => s.ShowId).ToList();
            var ids = shows.Select(s => s.ShowId).ToList();
            var existing = await db.Nanogenres.Where(n => ids.Contains(n.ShowId)).ToDictionaryAsync(n => n.ShowId, ct);
            var changed = false;
            foreach (var show in shows)
            {
                if (!existing.TryGetValue(show.ShowId, out var row))
                {
                    row = new ShowNanogenres { ShowId = show.ShowId };
                    db.Nanogenres.Add(row);
                }
                else if (row.Names.SequenceEqual(show.Nanogenres))
                {
                    continue;
                }
                row.Names = show.Nanogenres.ToList();
                changed = true;
            }

            if (changed)
            {
                await MarkEveryoneDirtyAsync(ct);
            }
        }, ct);
    }

    /// <summary>
    /// Each show's traits replace the ones held; a show sent without traits has none any more.
    /// </summary>
    public async Task HandleAsync(ShowDnaChangedIntegrationEvent e, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<ShowFeaturesHandler>(e), async () =>
        {
            var shows = e.Shows.DistinctBy(s => s.ShowId).ToList();
            var ids = shows.Select(s => s.ShowId).ToList();
            var existing = await db.Dna.Where(d => ids.Contains(d.ShowId)).ToDictionaryAsync(d => d.ShowId, ct);
            var now = time.GetUtcNow().UtcDateTime;
            var changed = false;
            foreach (var show in shows)
            {
                if (!existing.TryGetValue(show.ShowId, out var dna))
                {
                    dna = new ShowDna { ShowId = show.ShowId };
                    db.Dna.Add(dna);
                }
                else if (dna.Traits.Count == show.Traits.Count && show.Traits.All(t => dna.Traits.TryGetValue(t.Key, out var v) && v == t.Value))
                {
                    continue;
                }

                dna.Traits = new Dictionary<string, double>(show.Traits);
                dna.UpdatedAtUtc = now;
                changed = true;
            }

            if (changed)
            {
                await MarkEveryoneDirtyAsync(ct);
            }
        }, ct);
    }

    public Task HandleAsync(ShowAddedIntegrationEvent e, CancellationToken ct) =>
        UpsertAsync(e, e.ShowId, e.Title, e.PosterUrl, e.Status, e.Genres, e.Keywords, e.CastNames, e.SimilarShowIds, e.Popularity, ct);

    public Task HandleAsync(ShowUpdatedIntegrationEvent e, CancellationToken ct) =>
        UpsertAsync(e, e.ShowId, e.Title, e.PosterUrl, e.Status, e.Genres, e.Keywords, e.CastNames, e.SimilarShowIds, e.Popularity, ct);

    /// <summary>
    /// Any user's picks can depend on any show's DNA or nanogenres: rebuild every list that isn't already queued.
    /// </summary>
    private async Task MarkEveryoneDirtyAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var queued = db.DirtyUsers.Select(d => d.UserId);
        var users = await db.Signals.Select(s => s.UserId).Distinct().Where(u => !queued.Contains(u)).ToListAsync(ct);
        db.DirtyUsers.AddRange(users.Select(u => new DirtyUser { UserId = u, MarkedAtUtc = now }));
    }

    private async Task UpsertAsync(
        IntegrationEvent e, Guid showId, string title, string? posterUrl, ShowStatus status,
        IReadOnlyList<string> genres, IReadOnlyList<string> keywords, IReadOnlyList<string> cast,
        IReadOnlyList<Guid> similar, double popularity, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<ShowFeaturesHandler>(e), async () =>
        {
            var show = await db.Shows.FindAsync([showId], ct);
            if (show is null)
            {
                show = new ShowFeatures { ShowId = showId, Title = title };
                db.Shows.Add(show);
            }
            else if (show.AsOfUtc > e.CreatedAt.UtcDateTime)
            {
                // A newer event about the show is already here: this one arrived late.
                return;
            }

            show.AsOfUtc = e.CreatedAt.UtcDateTime;
            show.Title = title;
            show.PosterUrl = posterUrl;
            show.Status = status;
            show.Genres = genres.ToList();
            show.Keywords = keywords.ToList();
            show.CastNames = cast.ToList();
            show.SimilarShowIds = similar.ToList();
            show.Popularity = popularity;
            show.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        }, ct);
    }
}

/// <summary>
/// Updates a user's signals from follows, watches and ratings, and flags their list for a rebuild.
/// </summary>
public sealed class UserSignalHandler(RecommendationsContext db, RecommendationStore store) :
    IIntegrationEventHandler<ShowFollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowUnfollowedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeWatchedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeUnwatchedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatingRemovedIntegrationEvent>
{
    public Task HandleAsync(ShowFollowedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => { Follow(s, true, e.CreatedAt.UtcDateTime); return Task.CompletedTask; }, ct);

    public Task HandleAsync(ShowUnfollowedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => { Follow(s, false, e.CreatedAt.UtcDateTime); return Task.CompletedTask; }, ct);

    public Task HandleAsync(EpisodeWatchedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, async s => s.EpisodesWatched += await WatchedAsync(e, ct), ct);

    public Task HandleAsync(EpisodeUnwatchedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, async s => s.EpisodesWatched = Math.Max(0, s.EpisodesWatched - await UnwatchedAsync(e, s, ct)), ct);

    public Task HandleAsync(ShowRatedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => { Rate(s, e.Stars, e.CreatedAt.UtcDateTime); return Task.CompletedTask; }, ct);

    public Task HandleAsync(ShowRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => { Rate(s, null, e.CreatedAt.UtcDateTime); return Task.CompletedTask; }, ct);

    /// <summary>
    /// Keeps a row for each episode the event says was watched, and returns how many are new: an episode already here
    /// (watched again, or the event for it arriving twice under two ids) adds nothing to the count, only a later time.
    /// </summary>
    private async Task<int> WatchedAsync(EpisodeWatchedIntegrationEvent e, CancellationToken ct)
    {
        var ids = e.EpisodeIds.Distinct().ToList();
        var existing = await db.Watches.Where(w => w.UserId == e.UserId && ids.Contains(w.EpisodeId)).ToListAsync(ct);
        foreach (var watch in existing)
        {
            watch.RecordedAtUtc = SnapshotRepair.Recorded(watch.RecordedAtUtc, e.CreatedAt);
        }
        var added = ids.Except(existing.Select(w => w.EpisodeId))
            .Select(id => new UserWatch { UserId = e.UserId, EpisodeId = id, ShowId = e.ShowId, RecordedAtUtc = e.CreatedAt.UtcDateTime })
            .ToList();
        db.Watches.AddRange(added);
        return added.Count;
    }

    /// <summary>
    /// Removes the episode's row unless it was watched again after the unwatch was sent, and returns how much comes off
    /// the count: one for a row removed. A member counted before rows were kept has a count above the rows held for the
    /// show (none, or only those watched since) until Tracking's next snapshot brings the rest: the episode is then one
    /// of those counted without a row, and the count goes down by one, as it always did.
    /// </summary>
    private async Task<int> UnwatchedAsync(EpisodeUnwatchedIntegrationEvent e, UserShowSignal signal, CancellationToken ct)
    {
        // Remembered, so a snapshot taken before the unwatch doesn't bring the episode back.
        await db.MarkRemovedAsync(Unwatched, e.UserId, e.EpisodeId, e.CreatedAt, ct);
        var removed = await db.Watches
            .Where(w => w.UserId == e.UserId && w.EpisodeId == e.EpisodeId && w.RecordedAtUtc <= e.CreatedAt.UtcDateTime)
            .ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            return removed;
        }
        // The episode still has its row: it was watched again after this unwatch was sent, and nothing comes off.
        if (await db.Watches.AnyAsync(w => w.UserId == e.UserId && w.EpisodeId == e.EpisodeId, ct))
        {
            return 0;
        }
        var rows = await db.Watches.CountAsync(w => w.UserId == e.UserId && w.ShowId == e.ShowId, ct);
        return signal.EpisodesWatched > rows ? 1 : 0;
    }

    /// <summary>
    /// The kind an unwatch is remembered under (<see cref="InboxExtensions.MarkRemovedAsync"/>).
    /// </summary>
    internal const string Unwatched = "watch";

    // What the owning service sent last stands: an older follow, unfollow, rating or removal that arrives after it is
    // left out.
    private static void Follow(UserShowSignal signal, bool followed, DateTime at)
    {
        if (signal.FollowAsOfUtc <= at)
        {
            (signal.Followed, signal.FollowAsOfUtc) = (followed, at);
        }
    }

    private static void Rate(UserShowSignal signal, int? stars, DateTime at)
    {
        if (signal.RatingAsOfUtc <= at)
        {
            (signal.Rating, signal.RatingAsOfUtc) = (stars, at);
        }
    }

    private async Task UpdateAsync(IntegrationEvent e, string userId, Guid showId, Func<UserShowSignal, Task> apply, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserSignalHandler>(e), async () =>
        {
            var signal = await db.Signals.FindAsync([userId, showId], ct);
            if (signal is null)
            {
                signal = new UserShowSignal { UserId = userId, ShowId = showId };
                db.Signals.Add(signal);
            }

            await apply(signal);
            // By the sender's clock, which is what a snapshot's time is compared with; never back in time.
            signal.UpdatedAtUtc = SnapshotRepair.Recorded(signal.UpdatedAtUtc, e.CreatedAt);

            await store.MarkDirtyAsync(userId, ct);
        }, ct);
    }
}

/// <summary>
/// Repairs a user's signals from Tracking's and Ratings' daily snapshots (follows, episodes watched per show, ratings).
/// A follow or rating changed after the snapshot was taken is left alone; watched episodes are repaired row by row.
/// </summary>
public sealed class SnapshotHandler(RecommendationsContext db, RecommendationStore store) :
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>,
    IIntegrationEventHandler<RatingsSnapshotIntegrationEvent>
{
    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var followed = e.Follows.Select(f => f.ShowId).ToHashSet();
        return RepairAsync(e, e.UserId, e.TakenAtUtc, followed.Union(e.Watches.Select(w => w.ShowId)),
            signal => (signal.Followed, signal.FollowAsOfUtc) = (followed.Contains(signal.ShowId), e.TakenAtUtc.UtcDateTime),
            ct, () => RepairWatchesAsync(e, ct));
    }

    /// <summary>
    /// Repairs the member's watched episodes from the snapshot, as the other copies are (<see cref="SnapshotRepair"/>),
    /// and returns how many each show is left with: the snapshot's, and any recorded after it was taken. This is also
    /// what first gives rows to a member counted before rows were kept.
    /// </summary>
    private async Task<Dictionary<Guid, int>> RepairWatchesAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var held = await db.Watches.Where(w => w.UserId == e.UserId).ToListAsync(ct);
        var watches = SnapshotRepair.Of(held, e.Watches, w => w.EpisodeId, w => w.EpisodeId, w => w.RecordedAtUtc, e.TakenAtUtc);
        // Not the ones unwatched after the snapshot was taken: their rows are gone, and the snapshot still lists them.
        var unwatched = await db.RemovedSinceAsync(UserSignalHandler.Unwatched, e.UserId, watches.Missing.Select(w => w.EpisodeId).ToList(), e.TakenAtUtc, ct);
        var missing = watches.Missing.Where(w => !unwatched.Contains(w.EpisodeId))
            .Select(w => new UserWatch { UserId = e.UserId, EpisodeId = w.EpisodeId, ShowId = w.ShowId, RecordedAtUtc = e.TakenAtUtc.UtcDateTime })
            .ToList();
        db.Watches.AddRange(missing);
        db.Watches.RemoveRange(watches.Gone);
        return held.Except(watches.Gone).Concat(missing).GroupBy(w => w.ShowId).ToDictionary(g => g.Key, g => g.Count());
    }

    public Task HandleAsync(RatingsSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var ratings = e.Shows.DistinctBy(r => r.ShowId).ToDictionary(r => r.ShowId, r => r.Stars);
        return RepairAsync(e, e.UserId, e.TakenAtUtc, ratings.Keys, signal => (signal.Rating, signal.RatingAsOfUtc) = (ratings.TryGetValue(signal.ShowId, out var stars) ? stars : null, e.TakenAtUtc.UtcDateTime), ct);
    }

    /// <param name="shows">Shows the snapshot has something for; the user's other signals are repaired too.</param>
    /// <param name="watched">Repairs the watched episodes and gives each show's count, for a snapshot that carries them.</param>
    private async Task RepairAsync(IntegrationEvent e, string userId, DateTimeOffset takenAt, IEnumerable<Guid> shows,
        Action<UserShowSignal> apply, CancellationToken ct, Func<Task<Dictionary<Guid, int>>>? watched = null)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<SnapshotHandler>(e), async () =>
        {
            var signals = await db.Signals.Where(s => s.UserId == userId).ToDictionaryAsync(s => s.ShowId, ct);
            var counts = watched is null ? null : await watched();
            foreach (var showId in shows.Concat((IEnumerable<Guid>?)counts?.Keys ?? []).Distinct().Where(id => !signals.ContainsKey(id)).ToList())
            {
                var added = new UserShowSignal { UserId = userId, ShowId = showId };
                db.Signals.Add(added);
                signals[showId] = added;
            }

            var changed = false;
            // The count is the rows', whenever the signal was last touched: the rows already keep what was watched
            // after the snapshot was taken.
            foreach (var signal in counts is null ? [] : signals.Values.Where(s => s.EpisodesWatched != counts.GetValueOrDefault(s.ShowId)))
            {
                signal.EpisodesWatched = counts!.GetValueOrDefault(signal.ShowId);
                changed = true;
            }
            foreach (var signal in signals.Values.Where(s => s.UpdatedAtUtc < takenAt.UtcDateTime))
            {
                var before = (signal.Followed, signal.EpisodesWatched, signal.Rating);
                apply(signal);
                if (before != (signal.Followed, signal.EpisodesWatched, signal.Rating))
                {
                    signal.UpdatedAtUtc = takenAt.UtcDateTime;
                    changed = true;
                }
            }

            if (changed)
            {
                await store.MarkDirtyAsync(userId, ct);
            }
        }, ct);
    }
}

public sealed class UserDeletedHandler(RecommendationsContext db) : IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    public async Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(e.UserId, ct);
        await db.Signals.Where(s => s.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Watches.Where(w => w.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Dismissals.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.UserRecommendations.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.DirtyUsers.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Plans.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
    }
}
