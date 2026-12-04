using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.IntegrationEvents;

/// <summary>
/// Turns users' tracking and rating events into feed items. Undoing something (unwatching, unfollowing, removing a
/// rating) takes it back out of the feed, so followers never see what the user took back.
/// </summary>
public sealed class ActivityEventHandlers(SocialContext db) :
    IIntegrationEventHandler<EpisodeWatchedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeUnwatchedIntegrationEvent>,
    IIntegrationEventHandler<ShowCompletedIntegrationEvent>,
    IIntegrationEventHandler<ShowFollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowUnfollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatingRemovedIntegrationEvent>
{
    /// <summary>
    /// Episodes of one show watched within this of the last are added to the same item.
    /// </summary>
    public static readonly TimeSpan SessionGap = TimeSpan.FromHours(6);

    /// <summary>
    /// Rating a show again within this replaces the rating in the feed rather than adding another.
    /// </summary>
    private static readonly TimeSpan RerateWindow = TimeSpan.FromDays(1);

    public Task HandleAsync(EpisodeWatchedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = (e.WatchedAtUtc ?? e.CreatedAt).UtcDateTime;
            var recent = await db.Activities
                .Where(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Watched
                    && a.OccurredAtUtc >= at - SessionGap && a.OccurredAtUtc <= at + SessionGap)
                .OrderByDescending(a => a.OccurredAtUtc)
                .FirstOrDefaultAsync(ct);
            // Watching a show you don't follow follows it too; the watch says all that, so the follow isn't shown.
            await db.Activities
                .Where(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Followed
                    && a.OccurredAtUtc >= at - SessionGap && a.OccurredAtUtc <= at + SessionGap)
                .ExecuteDeleteAsync(ct);

            if (recent is null)
            {
                db.Activities.Add(new Activity
                {
                    Id = Guid.CreateVersion7(),
                    UserId = e.UserId,
                    Kind = ActivityKinds.Watched,
                    ShowId = e.ShowId,
                    EpisodeIds = e.EpisodeIds.Distinct().ToList(),
                    OccurredAtUtc = at
                });
                return;
            }

            recent.EpisodeIds = recent.EpisodeIds.Union(e.EpisodeIds).ToList();
            recent.OccurredAtUtc = at > recent.OccurredAtUtc ? at : recent.OccurredAtUtc;
        }, ct);

    public Task HandleAsync(EpisodeUnwatchedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var items = await db.Activities
                .Where(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Watched && a.EpisodeIds.Contains(e.EpisodeId))
                .ToListAsync(ct);
            foreach (var item in items)
            {
                item.EpisodeIds = item.EpisodeIds.Where(id => id != e.EpisodeId).ToList();
                if (item.EpisodeIds.Count == 0)
                {
                    db.Activities.Remove(item);
                }
            }
        }, ct);

    public Task HandleAsync(ShowCompletedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () =>
        {
            Add(e.UserId, ActivityKinds.Finished, e.ShowId, e.CreatedAt);
            return Task.CompletedTask;
        }, ct);

    /// <summary>
    /// A follow that comes with a watch of the same show (watching follows it) is left to the watch.
    /// </summary>
    public Task HandleAsync(ShowFollowedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var watched = await db.Activities.AnyAsync(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Watched
                && a.OccurredAtUtc >= at - SessionGap && a.OccurredAtUtc <= at + SessionGap, ct);
            if (!watched)
            {
                Add(e.UserId, ActivityKinds.Followed, e.ShowId, e.CreatedAt);
            }
        }, ct);

    public Task HandleAsync(ShowUnfollowedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () =>
            // Not a follow made after the unfollow was sent (followed again).
            db.Activities.Where(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Followed
                && a.OccurredAtUtc <= e.CreatedAt.UtcDateTime).ExecuteDeleteAsync(ct), ct);

    public Task HandleAsync(ShowRatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var since = at - RerateWindow;
            if (await db.Activities.Where(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Rated && a.OccurredAtUtc >= since)
                    .OrderByDescending(a => a.OccurredAtUtc).FirstOrDefaultAsync(ct) is { } recent)
            {
                // An older rating that arrives after a newer one changes nothing.
                if (recent.OccurredAtUtc <= at)
                {
                    recent.Stars = e.Stars;
                    recent.OccurredAtUtc = at;
                }
                return;
            }
            Add(e.UserId, ActivityKinds.Rated, e.ShowId, e.CreatedAt, e.Stars);
        }, ct);

    public Task HandleAsync(ShowRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () =>
            // Not a rating made after the removal was sent.
            db.Activities.Where(a => a.UserId == e.UserId && a.ShowId == e.ShowId && a.Kind == ActivityKinds.Rated
                && a.OccurredAtUtc <= e.CreatedAt.UtcDateTime).ExecuteDeleteAsync(ct), ct);

    private void Add(string userId, string kind, Guid showId, DateTimeOffset at, int? stars = null) =>
        db.Activities.Add(new Activity { Id = Guid.CreateVersion7(), UserId = userId, Kind = kind, ShowId = showId, Stars = stars, OccurredAtUtc = at.UtcDateTime });

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ActivityEventHandlers>(e), apply, ct);
}
