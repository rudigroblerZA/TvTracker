using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.IntegrationEvents;

/// <summary>
/// Keeps each user's followed shows, ratings and watched episodes: what "people you follow" on a show page and "watching
/// together" read. Tracking's and Ratings' daily snapshots fill it for users from before Social, and repair it after a
/// lost event, as Analytics does: anything recorded after the snapshot was taken is kept.
/// </summary>
public sealed class UserStateHandlers(SocialContext db) :
    IIntegrationEventHandler<EpisodeWatchedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeUnwatchedIntegrationEvent>,
    IIntegrationEventHandler<ShowFollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowUnfollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatingRemovedIntegrationEvent>,
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>,
    IIntegrationEventHandler<RatingsSnapshotIntegrationEvent>
{
    public Task HandleAsync(EpisodeWatchedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () =>
        {
            var ids = e.EpisodeIds.Distinct().ToList();
            var existing = await db.Watches.Where(w => w.UserId == e.UserId && ids.Contains(w.EpisodeId)).ToListAsync(ct);
            foreach (var watch in existing)
            {
                watch.RecordedAtUtc = SnapshotRepair.Recorded(watch.RecordedAtUtc, e.CreatedAt);
            }
            var absent = ids.Except(existing.Select(w => w.EpisodeId)).ToList();
            // Not the ones unmarked after this was sent (Removals).
            var unmarked = await db.RemovedSinceAsync(Removals.Watch, e.UserId, absent, e.CreatedAt, ct);
            db.Watches.AddRange(absent.Where(id => !unmarked.Contains(id)).Select(id => new UserWatch
            {
                UserId = e.UserId,
                EpisodeId = id,
                ShowId = e.ShowId,
                WatchedAtUtc = (e.WatchedAtUtc ?? e.CreatedAt).UtcDateTime,
                RecordedAtUtc = e.CreatedAt.UtcDateTime
            }));
        }, ct);

    public Task HandleAsync(EpisodeUnwatchedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () =>
        {
            await db.MarkRemovedAsync(Removals.Watch, e.UserId, e.EpisodeId, e.CreatedAt, ct);
            // Not a mark made after the unmarking was sent (watched again).
            await db.Watches.Where(w => w.UserId == e.UserId && w.EpisodeId == e.EpisodeId && w.RecordedAtUtc <= e.CreatedAt.UtcDateTime).ExecuteDeleteAsync(ct);
        }, ct);

    public Task HandleAsync(ShowFollowedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () =>
            Follow(await ShowAsync(e.UserId, e.ShowId, ct), true, e.CreatedAt.UtcDateTime), ct);

    public Task HandleAsync(ShowUnfollowedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () =>
            Follow(await ShowAsync(e.UserId, e.ShowId, ct), false, e.CreatedAt.UtcDateTime), ct);

    public Task HandleAsync(ShowRatedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () => Rate(await ShowAsync(e.UserId, e.ShowId, ct), e.Stars, e.CreatedAt.UtcDateTime), ct);

    public Task HandleAsync(ShowRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () => Rate(await ShowAsync(e.UserId, e.ShowId, ct), null, e.CreatedAt.UtcDateTime), ct);

    // The follow or unfollow Tracking sent last stands: an older one that arrives after it is left out. A follow keeps
    // the time they first followed.
    private static void Follow(UserShow show, bool followed, DateTime at)
    {
        if (show.FollowAsOfUtc <= at)
        {
            show.Followed = followed;
            show.FollowedAtUtc = followed ? show.FollowedAtUtc ?? at : null;
            show.FollowAsOfUtc = at;
        }
    }

    // The rating Ratings sent last stands: an older rating, or an older removal, that arrives after it is left out.
    private static void Rate(UserShow show, int? stars, DateTime at)
    {
        if (show.StarsAsOfUtc <= at)
        {
            (show.Stars, show.StarsAsOfUtc) = (stars, at);
        }
    }

    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () =>
        {
            var takenAt = e.TakenAtUtc.UtcDateTime;
            var watches = SnapshotRepair.Of(await db.Watches.Where(w => w.UserId == e.UserId).ToListAsync(ct), e.Watches,
                w => w.EpisodeId, w => w.EpisodeId, w => w.RecordedAtUtc, e.TakenAtUtc);
            // Not what they unmarked after the snapshot was taken: it still lists those (Removals).
            var unmarked = await db.RemovedSinceAsync(Removals.Watch, e.UserId, watches.Missing.Select(w => w.EpisodeId).ToList(), e.TakenAtUtc, ct);
            db.Watches.AddRange(watches.Missing.Where(w => !unmarked.Contains(w.EpisodeId)).Select(w => new UserWatch
            {
                UserId = e.UserId,
                EpisodeId = w.EpisodeId,
                ShowId = w.ShowId,
                WatchedAtUtc = w.WatchedAtUtc.UtcDateTime,
                RecordedAtUtc = takenAt
            }));
            db.Watches.RemoveRange(watches.Gone);

            var shows = await db.UserShows.Where(s => s.UserId == e.UserId).ToDictionaryAsync(s => s.ShowId, ct);
            // A follow is a mark on the member's row for the show, which their rating shares: missing sets it (on a new
            // row if need be), gone clears it. One with no time is from before times were kept, and is left.
            var follows = SnapshotRepair.Of(shows.Values.Where(s => s.Followed).ToList(), e.Follows,
                s => s.ShowId, f => f.ShowId, s => s.FollowedAtUtc, e.TakenAtUtc);
            foreach (var follow in follows.Missing)
            {
                if (!shows.TryGetValue(follow.ShowId, out var show))
                {
                    db.UserShows.Add(show = new UserShow { UserId = e.UserId, ShowId = follow.ShowId });
                }
                else if (show.FollowAsOfUtc > takenAt)
                {
                    // Unfollowed after the snapshot was taken.
                    continue;
                }
                show.Followed = true;
                show.FollowedAtUtc ??= follow.FollowedAtUtc.UtcDateTime;
                show.FollowAsOfUtc = takenAt;
            }
            foreach (var (show, follow) in follows.Both)
            {
                show.FollowedAtUtc ??= follow.FollowedAtUtc.UtcDateTime;
            }
            foreach (var show in follows.Gone.Where(s => s.FollowAsOfUtc <= takenAt))
            {
                show.Followed = false;
                show.FollowedAtUtc = null;
                show.FollowAsOfUtc = takenAt;
            }
        }, ct);

    /// <summary>
    /// A rating changed after the snapshot was taken keeps what it was changed to.
    /// </summary>
    public Task HandleAsync(RatingsSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserStateHandlers>(e), async () =>
        {
            var takenAt = e.TakenAtUtc.UtcDateTime;
            var shows = await db.UserShows.Where(s => s.UserId == e.UserId).ToDictionaryAsync(s => s.ShowId, ct);
            var ratings = e.Shows.DistinctBy(r => r.ShowId).ToDictionary(r => r.ShowId, r => r.Stars);
            foreach (var (showId, stars) in ratings)
            {
                if (!shows.TryGetValue(showId, out var show))
                {
                    db.UserShows.Add(show = new UserShow { UserId = e.UserId, ShowId = showId });
                    shows[showId] = show;
                }
                if (show.Stars != stars)
                {
                    Rate(show, stars, takenAt);
                }
            }
            foreach (var show in shows.Values.Where(s => s.Stars is not null && !ratings.ContainsKey(s.ShowId)))
            {
                Rate(show, null, takenAt);
            }
        }, ct);

    private async Task<UserShow> ShowAsync(string userId, Guid showId, CancellationToken ct)
    {
        if (await db.UserShows.FindAsync([userId, showId], ct) is { } show)
        {
            return show;
        }
        show = new UserShow { UserId = userId, ShowId = showId };
        db.UserShows.Add(show);
        return show;
    }
}
