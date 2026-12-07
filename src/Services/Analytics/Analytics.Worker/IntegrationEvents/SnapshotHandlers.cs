using Analytics.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Analytics.Worker.IntegrationEvents;

/// <summary>
/// Repairs a user's watches, follows and ratings from Tracking's and Ratings' daily snapshots: adds what's missing and
/// removes what's gone. A row recorded after the snapshot was taken is kept, since the snapshot can't know about it;
/// a rating changed after it was taken likewise keeps its stars.
/// </summary>
public sealed partial class SnapshotHandlers(AnalyticsContext db, ILogger<SnapshotHandlers> logger) :
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>,
    IIntegrationEventHandler<RatingsSnapshotIntegrationEvent>
{
    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SnapshotHandlers>(e), () => RepairActivityAsync(e, ct), ct);

    private async Task RepairActivityAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var takenAt = e.TakenAtUtc.UtcDateTime;
        // By when the mark reached Tracking, not the watch time the user gave (SnapshotRepair).
        var watches = SnapshotRepair.Of(await db.Watches.Where(w => w.UserId == e.UserId).ToListAsync(ct), e.Watches,
            w => w.EpisodeId, w => w.EpisodeId, w => w.RecordedAtUtc, e.TakenAtUtc);
        // Not what they took back after the snapshot was taken: it still lists those (Removals).
        var unmarked = await db.RemovedSinceAsync(Removals.Watch, e.UserId, watches.Missing.Select(w => w.EpisodeId).ToList(), e.TakenAtUtc, ct);
        var addWatches = watches.Missing
            .Where(w => !unmarked.Contains(w.EpisodeId))
            .Select(w => new UserEpisodeWatch
            {
                UserId = e.UserId,
                EpisodeId = w.EpisodeId,
                ShowId = w.ShowId,
                WatchedAtUtc = w.WatchedAtUtc.UtcDateTime,
                RecordedAtUtc = takenAt
            })
            .ToList();
        db.Watches.AddRange(addWatches);
        db.Watches.RemoveRange(watches.Gone);

        var follows = SnapshotRepair.Of(await db.Follows.Where(f => f.UserId == e.UserId).ToListAsync(ct), e.Follows,
            f => f.ShowId, f => f.ShowId, f => f.FollowedAtUtc, e.TakenAtUtc);
        var unfollowed = await db.RemovedSinceAsync(Removals.Follow, e.UserId, follows.Missing.Select(f => f.ShowId).ToList(), e.TakenAtUtc, ct);
        var addFollows = follows.Missing
            .Where(f => !unfollowed.Contains(f.ShowId))
            .Select(f => new UserFollow { UserId = e.UserId, ShowId = f.ShowId, FollowedAtUtc = f.FollowedAtUtc.UtcDateTime })
            .ToList();
        db.Follows.AddRange(addFollows);
        db.Follows.RemoveRange(follows.Gone);

        if (addWatches.Count + watches.Gone.Count + addFollows.Count + follows.Gone.Count > 0)
        {
            ActivityRepaired(logger,
                e.UserId, addWatches.Count, watches.Gone.Count, addFollows.Count, follows.Gone.Count);
            await db.MarkRecommendationsDueAsync(e.UserId, e.TakenAtUtc, ct);
        }
    }

    public Task HandleAsync(RatingsSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SnapshotHandlers>(e), () => RepairRatingsAsync(e, ct), ct);

    private async Task RepairRatingsAsync(RatingsSnapshotIntegrationEvent e, CancellationToken ct)
    {
        var changes = 0;
        var takenAt = e.TakenAtUtc.UtcDateTime;
        var shows = await db.ShowRatings.Where(r => r.UserId == e.UserId).ToDictionaryAsync(r => r.ShowId, ct);
        // Not a rating they removed after the snapshot was taken: it still lists those (Removals).
        var removedShows = await db.RemovedSinceAsync(Removals.ShowRating, e.UserId,
            e.Shows.Select(r => r.ShowId).Where(id => !shows.ContainsKey(id)).ToList(), e.TakenAtUtc, ct);
        foreach (var rating in e.Shows.DistinctBy(r => r.ShowId).Where(r => !removedShows.Contains(r.ShowId)))
        {
            if (!shows.Remove(rating.ShowId, out var existing))
            {
                db.ShowRatings.Add(new UserShowRating { UserId = e.UserId, ShowId = rating.ShowId, Stars = rating.Stars, RatedAtUtc = takenAt });
                changes++;
            }
            else if (existing.Stars != rating.Stars && existing.RatedAtUtc <= takenAt)
            {
                (existing.Stars, existing.RatedAtUtc) = (rating.Stars, takenAt);
                changes++;
            }
        }
        var goneShows = shows.Values.Where(r => r.RatedAtUtc <= takenAt).ToList();
        db.ShowRatings.RemoveRange(goneShows);
        changes += goneShows.Count;
        if (changes > 0)
        {
            // Only the shows' stars weigh in the member's picks.
            await db.MarkRecommendationsDueAsync(e.UserId, e.TakenAtUtc, ct);
        }

        var episodes = await db.EpisodeRatings.Where(r => r.UserId == e.UserId).ToDictionaryAsync(r => r.EpisodeId, ct);
        var removedEpisodes = await db.RemovedSinceAsync(Removals.EpisodeRating, e.UserId,
            e.Episodes.Select(r => r.EpisodeId).Where(id => !episodes.ContainsKey(id)).ToList(), e.TakenAtUtc, ct);
        foreach (var rating in e.Episodes.DistinctBy(r => r.EpisodeId).Where(r => !removedEpisodes.Contains(r.EpisodeId)))
        {
            if (!episodes.Remove(rating.EpisodeId, out var existing))
            {
                db.EpisodeRatings.Add(new UserEpisodeRating { UserId = e.UserId, EpisodeId = rating.EpisodeId, ShowId = rating.ShowId, Stars = rating.Stars, RatedAtUtc = takenAt });
                changes++;
            }
            else if (existing.Stars != rating.Stars && existing.RatedAtUtc <= takenAt)
            {
                (existing.Stars, existing.RatedAtUtc) = (rating.Stars, takenAt);
                changes++;
            }
        }
        var goneEpisodes = episodes.Values.Where(r => r.RatedAtUtc <= takenAt).ToList();
        db.EpisodeRatings.RemoveRange(goneEpisodes);
        changes += goneEpisodes.Count;

        if (changes > 0)
        {
            RatingsRepaired(logger, e.UserId, changes);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Repaired {UserId}'s activity from Tracking's snapshot: watches +{AddedWatches} -{RemovedWatches}, follows +{AddedFollows} -{RemovedFollows}")]
    private static partial void ActivityRepaired(ILogger logger, string userId, int addedWatches, int removedWatches, int addedFollows, int removedFollows);

    [LoggerMessage(Level = LogLevel.Information, Message = "Repaired {UserId}'s ratings from Ratings' snapshot: {Changes} changed")]
    private static partial void RatingsRepaired(ILogger logger, string userId, int changes);
}
