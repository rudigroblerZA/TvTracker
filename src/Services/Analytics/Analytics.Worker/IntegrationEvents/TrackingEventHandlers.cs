using Analytics.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Analytics.Worker.IntegrationEvents;

/// <summary>
/// Keeps each user's watched episodes and follows, and marks their "for you" list to be worked out again. Only
/// aggregates ever leave this service.
/// </summary>
public sealed class TrackingEventHandlers(AnalyticsContext db) :
    IIntegrationEventHandler<EpisodeWatchedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeUnwatchedIntegrationEvent>,
    IIntegrationEventHandler<ShowFollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowUnfollowedIntegrationEvent>
{
    public Task HandleAsync(EpisodeWatchedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var ids = e.EpisodeIds.Distinct().ToList();
            var existing = await db.Watches
                .Where(w => w.UserId == e.UserId && ids.Contains(w.EpisodeId))
                .ToListAsync(ct);
            foreach (var watch in existing)
            {
                watch.RecordedAtUtc = SnapshotRepair.Recorded(watch.RecordedAtUtc, e.CreatedAt);
            }

            var absent = ids.Except(existing.Select(w => w.EpisodeId)).ToList();
            // Not the ones unmarked after this was sent (Removals).
            var unmarked = await db.RemovedSinceAsync(Removals.Watch, e.UserId, absent, e.CreatedAt, ct);
            db.Watches.AddRange(absent.Where(id => !unmarked.Contains(id)).Select(id => new UserEpisodeWatch
            {
                UserId = e.UserId,
                EpisodeId = id,
                ShowId = e.ShowId,
                WatchedAtUtc = (e.WatchedAtUtc ?? e.CreatedAt).UtcDateTime,
                RecordedAtUtc = e.CreatedAt.UtcDateTime
            }));
            await db.MarkRecommendationsDueAsync(e.UserId, e.CreatedAt, ct);
        }, ct);

    public Task HandleAsync(EpisodeUnwatchedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            await db.MarkRemovedAsync(Removals.Watch, e.UserId, e.EpisodeId, e.CreatedAt, ct);
            // Not a mark made after the unmarking was sent (watched again).
            if (await db.Watches.FindAsync([e.UserId, e.EpisodeId], ct) is { } watch && watch.RecordedAtUtc <= e.CreatedAt.UtcDateTime)
            {
                db.Watches.Remove(watch);
            }
            await db.MarkRecommendationsDueAsync(e.UserId, e.CreatedAt, ct);
        }, ct);

    public Task HandleAsync(ShowFollowedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            if (await db.Follows.FindAsync([e.UserId, e.ShowId], ct) is not { } follow)
            {
                // Not one they unfollowed after this was sent (Removals).
                if (!await db.RemovedSinceAsync(Removals.Follow, e.UserId, e.ShowId, e.CreatedAt, ct))
                {
                    db.Follows.Add(new UserFollow { UserId = e.UserId, ShowId = e.ShowId, FollowedAtUtc = e.CreatedAt.UtcDateTime });
                }
            }
            else
            {
                // Followed again, and the unfollow between never got here: an unfollow older than this mustn't remove it.
                follow.FollowedAtUtc = SnapshotRepair.Recorded(follow.FollowedAtUtc, e.CreatedAt);
            }
            await db.MarkRecommendationsDueAsync(e.UserId, e.CreatedAt, ct);
        }, ct);

    public Task HandleAsync(ShowUnfollowedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            await db.MarkRemovedAsync(Removals.Follow, e.UserId, e.ShowId, e.CreatedAt, ct);
            // Not a follow made after the unfollow was sent (followed again).
            if (await db.Follows.FindAsync([e.UserId, e.ShowId], ct) is { } follow && follow.FollowedAtUtc <= e.CreatedAt.UtcDateTime)
            {
                db.Follows.Remove(follow);
            }
            await db.MarkRecommendationsDueAsync(e.UserId, e.CreatedAt, ct);
        }, ct);

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<TrackingEventHandlers>(e), apply, ct);
}
