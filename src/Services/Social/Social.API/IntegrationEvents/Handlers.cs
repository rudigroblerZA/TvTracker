using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.IntegrationEvents;

/// <summary>
/// Keeps show titles, posters, episode numbers, air times and runtimes from the catalog, for the feed, comparing progress
/// and planning an evening for two.
/// </summary>
public sealed class CatalogEventHandlers(SocialContext db) :
    IIntegrationEventHandler<ShowAddedIntegrationEvent>,
    IIntegrationEventHandler<ShowUpdatedIntegrationEvent>,
    IIntegrationEventHandler<EpisodesScheduledIntegrationEvent>,
    IIntegrationEventHandler<EpisodeScheduledIntegrationEvent>
{
    public Task HandleAsync(ShowAddedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), () => UpsertShowAsync(e.ShowId, e.Title, e.PosterUrl, ct), ct);

    public Task HandleAsync(ShowUpdatedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), () => UpsertShowAsync(e.ShowId, e.Title, e.PosterUrl, ct), ct);

    public Task HandleAsync(EpisodesScheduledIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), async () =>
        {
            var ids = e.Episodes.Select(x => x.EpisodeId).ToList();
            var existing = await db.Episodes.Where(x => ids.Contains(x.EpisodeId)).ToDictionaryAsync(x => x.EpisodeId, ct);
            foreach (var episode in e.Episodes)
            {
                Upsert(existing.GetValueOrDefault(episode.EpisodeId), e.ShowId, episode.EpisodeId, episode.SeasonNumber, episode.EpisodeNumber, episode.AirsAtUtc, episode.RuntimeMinutes);
            }
        }, ct);

    public Task HandleAsync(EpisodeScheduledIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), async () =>
            Upsert(await db.Episodes.FindAsync([e.EpisodeId], ct), e.ShowId, e.EpisodeId, e.SeasonNumber, e.EpisodeNumber, e.AirsAtUtc, e.RuntimeMinutes), ct);

    private void Upsert(EpisodeCopy? episode, Guid showId, Guid episodeId, int season, int number, DateTimeOffset? airsAtUtc, int? runtimeMinutes)
    {
        if (episode is null)
        {
            db.Episodes.Add(new EpisodeCopy { EpisodeId = episodeId, ShowId = showId, SeasonNumber = season, EpisodeNumber = number, AirsAtUtc = airsAtUtc, RuntimeMinutes = runtimeMinutes });
            return;
        }
        episode.SeasonNumber = season;
        episode.EpisodeNumber = number;
        episode.AirsAtUtc = airsAtUtc;
        episode.RuntimeMinutes = runtimeMinutes;
    }

    private async Task UpsertShowAsync(Guid showId, string title, string? posterUrl, CancellationToken ct)
    {
        if (await db.Shows.FindAsync([showId], ct) is { } show)
        {
            show.Title = title;
            show.PosterUrl = posterUrl;
        }
        else
        {
            db.Shows.Add(new ShowCopy { ShowId = showId, Title = title, PosterUrl = posterUrl });
        }
    }
}

/// <summary>
/// Keeps users' display names from Identity, and forgets a deleted user entirely.
/// </summary>
public sealed class ProfileEventHandlers(SocialContext db, TimeProvider time) :
    IIntegrationEventHandler<UserRegisteredIntegrationEvent>,
    IIntegrationEventHandler<UserProfileUpdatedIntegrationEvent>,
    IIntegrationEventHandler<UserProfileSnapshotIntegrationEvent>,
    IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    // Registering says nothing about a picture: one set since (events arrive in any order) is kept.
    public Task HandleAsync(UserRegisteredIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => SetProfileAsync(e.CreatedAt.UtcDateTime, e.UserId, e.DisplayName, kept => kept, ct), ct);

    public Task HandleAsync(UserProfileUpdatedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => SetProfileAsync(e.CreatedAt.UtcDateTime, e.UserId, e.DisplayName, _ => e.Avatar, ct), ct);

    public Task HandleAsync(UserProfileSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => SetProfileAsync(e.CreatedAt.UtcDateTime, e.UserId, e.DisplayName, _ => e.Avatar, ct), ct);

    public async Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(e.UserId, ct);
        await db.Activities.Where(a => a.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Follows.Where(f => f.FollowerId == e.UserId || f.FolloweeId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Blocks.Where(b => b.BlockerId == e.UserId || b.BlockedId == e.UserId).ExecuteDeleteAsync(ct);
        await db.UserShows.Where(s => s.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Watches.Where(w => w.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.SharedLists.Where(l => l.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Profiles.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Plans.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Names and pictures arrive in any order (a snapshot can follow an update): the one Identity sent last wins, and
    /// an older one that arrives after it is left out. <paramref name="avatar"/> gives the picture from the one already kept (null for someone new), so an event
    /// that says nothing about pictures can leave it as it is.
    /// </summary>
    private async Task SetProfileAsync(DateTime at, string userId, string displayName, Func<string?, string?> avatar, CancellationToken ct)
    {
        var profile = await db.Profiles.FindAsync([userId], ct);
        var picture = avatar(profile?.Avatar);
        if (profile is null)
        {
            db.Profiles.Add(new Profile { UserId = userId, DisplayName = displayName, Avatar = picture, AsOfUtc = at, UpdatedAtUtc = time.GetUtcNow().UtcDateTime });
            return;
        }
        if (profile.AsOfUtc > at)
        {
            return;
        }
        profile.AsOfUtc = at;
        if (profile.DisplayName != displayName || profile.Avatar != picture)
        {
            profile.DisplayName = displayName;
            profile.Avatar = picture;
            profile.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        }
    }
}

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

/// <summary>
/// Keeps copies of the lists users share, from Tracking. An update older than the copy is ignored, since events can
/// arrive out of order; Tracking's daily snapshot repairs a copy that missed one.
/// </summary>
public sealed class SharedListHandlers(SocialContext db) :
    IIntegrationEventHandler<ListSharedIntegrationEvent>,
    IIntegrationEventHandler<ListUnsharedIntegrationEvent>,
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>
{
    public Task HandleAsync(ListSharedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SharedListHandlers>(e), async () =>
        {
            var copy = await db.SharedLists.FindAsync([e.ListId], ct);
            // Not a list unshared after this was sent (Removals): an older update arriving late doesn't share it again.
            if (copy is null && await db.RemovedSinceAsync(Removals.SharedList, e.UserId, e.ListId, e.UpdatedAtUtc, ct))
            {
                return;
            }
            Apply(copy, e.ListId, e.UserId, e.Name, e.Description, e.ShowIds, e.UpdatedAtUtc);
        }, ct);

    public Task HandleAsync(ListUnsharedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SharedListHandlers>(e), async () =>
        {
            // Remembered, so neither an older update nor a snapshot taken before the unshare brings the list back.
            await db.MarkRemovedAsync(Removals.SharedList, e.UserId, e.ListId, e.UpdatedAtUtc, ct);
            await db.SharedLists.Where(l => l.ListId == e.ListId && l.UpdatedAtUtc <= e.UpdatedAtUtc.UtcDateTime).ExecuteDeleteAsync(ct);
        }, ct);

    /// <summary>
    /// Snapshots from before list sharing carry no lists (null), and change nothing.
    /// </summary>
    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SharedListHandlers>(e), async () =>
        {
            if (e.SharedLists is not { } lists)
            {
                return;
            }

            var copies = await db.SharedLists.Where(l => l.UserId == e.UserId).ToDictionaryAsync(l => l.ListId, ct);
            // The lists unshared since the snapshot was taken, which it still names, stay away.
            var unshared = await db.RemovedSinceAsync(Removals.SharedList, e.UserId,
                lists.Select(l => l.ListId).Where(id => !copies.ContainsKey(id)).ToList(), e.TakenAtUtc, ct);
            foreach (var list in lists.Where(l => !unshared.Contains(l.ListId)))
            {
                Apply(copies.GetValueOrDefault(list.ListId), list.ListId, e.UserId, list.Name, list.Description, list.ShowIds, list.UpdatedAtUtc);
            }
            var shared = lists.Select(l => l.ListId).ToHashSet();
            db.SharedLists.RemoveRange(copies.Values.Where(l => !shared.Contains(l.ListId) && l.UpdatedAtUtc < e.TakenAtUtc.UtcDateTime));
        }, ct);

    private void Apply(SharedList? copy, Guid listId, string userId, string name, string? description, IReadOnlyList<Guid> showIds, DateTimeOffset updatedAt)
    {
        if (copy is null)
        {
            db.SharedLists.Add(new SharedList
            {
                ListId = listId,
                UserId = userId,
                Name = name,
                Description = description,
                ShowIds = showIds.ToList(),
                UpdatedAtUtc = updatedAt.UtcDateTime
            });
            return;
        }
        if (copy.UpdatedAtUtc > updatedAt.UtcDateTime)
        {
            return;
        }
        copy.Name = name;
        copy.Description = description;
        copy.ShowIds = showIds.ToList();
        copy.UpdatedAtUtc = updatedAt.UtcDateTime;
    }
}
