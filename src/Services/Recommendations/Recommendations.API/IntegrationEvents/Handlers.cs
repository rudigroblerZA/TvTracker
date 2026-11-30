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
        UpdateAsync(e, e.UserId, e.ShowId, s => Follow(s, true, e.CreatedAt.UtcDateTime), ct);

    public Task HandleAsync(ShowUnfollowedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => Follow(s, false, e.CreatedAt.UtcDateTime), ct);

    public Task HandleAsync(EpisodeWatchedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => s.EpisodesWatched += e.EpisodeIds.Count, ct);

    public Task HandleAsync(EpisodeUnwatchedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => s.EpisodesWatched = Math.Max(0, s.EpisodesWatched - 1), ct);

    public Task HandleAsync(ShowRatedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => Rate(s, e.Stars, e.CreatedAt.UtcDateTime), ct);

    public Task HandleAsync(ShowRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        UpdateAsync(e, e.UserId, e.ShowId, s => Rate(s, null, e.CreatedAt.UtcDateTime), ct);

    // What the owning service sent last stands: an older follow, unfollow, rating or removal that arrives after it is
    // left out. (Watched episodes are a count, which adding and taking away in any order leaves the same; a repeat is
    // put right by the daily snapshot.)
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

    private async Task UpdateAsync(IntegrationEvent e, string userId, Guid showId, Action<UserShowSignal> apply, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserSignalHandler>(e), async () =>
        {
            var signal = await db.Signals.FindAsync([userId, showId], ct);
            if (signal is null)
            {
                signal = new UserShowSignal { UserId = userId, ShowId = showId };
                db.Signals.Add(signal);
            }

            apply(signal);
            // By the sender's clock, which is what a snapshot's time is compared with; never back in time.
            signal.UpdatedAtUtc = SnapshotRepair.Recorded(signal.UpdatedAtUtc, e.CreatedAt);

            await store.MarkDirtyAsync(userId, ct);
        }, ct);
    }
}

/// <summary>
/// Repairs a user's signals from Tracking's and Ratings' daily snapshots (follows, episodes watched per show, ratings).
/// A signal updated after the snapshot was taken is left alone.
/// </summary>
public sealed class SnapshotHandler(RecommendationsContext db, RecommendationStore store) :
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>,
    IIntegrationEventHandler<RatingsSnapshotIntegrationEvent>
{
    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var followed = e.Follows.Select(f => f.ShowId).ToHashSet();
        var watched = e.Watches.DistinctBy(w => w.EpisodeId).GroupBy(w => w.ShowId).ToDictionary(g => g.Key, g => g.Count());
        return RepairAsync(e, e.UserId, e.TakenAtUtc, followed.Union(watched.Keys), signal =>
        {
            (signal.Followed, signal.FollowAsOfUtc) = (followed.Contains(signal.ShowId), e.TakenAtUtc.UtcDateTime);
            signal.EpisodesWatched = watched.GetValueOrDefault(signal.ShowId);
        }, ct);
    }

    public Task HandleAsync(RatingsSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var ratings = e.Shows.DistinctBy(r => r.ShowId).ToDictionary(r => r.ShowId, r => r.Stars);
        return RepairAsync(e, e.UserId, e.TakenAtUtc, ratings.Keys, signal => (signal.Rating, signal.RatingAsOfUtc) = (ratings.TryGetValue(signal.ShowId, out var stars) ? stars : null, e.TakenAtUtc.UtcDateTime), ct);
    }

    /// <param name="shows">Shows the snapshot has something for; the user's other signals are repaired too.</param>
    private async Task RepairAsync(IntegrationEvent e, string userId, DateTimeOffset takenAt, IEnumerable<Guid> shows,
        Action<UserShowSignal> apply, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<SnapshotHandler>(e), async () =>
        {
            var signals = await db.Signals.Where(s => s.UserId == userId).ToDictionaryAsync(s => s.ShowId, ct);
            foreach (var showId in shows.Where(id => !signals.ContainsKey(id)))
            {
                var added = new UserShowSignal { UserId = userId, ShowId = showId };
                db.Signals.Add(added);
                signals[showId] = added;
            }

            var changed = false;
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
        await db.Dismissals.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.UserRecommendations.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.DirtyUsers.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Plans.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
    }
}
