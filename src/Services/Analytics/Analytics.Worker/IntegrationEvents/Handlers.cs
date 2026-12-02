using Analytics.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Analytics.Worker.IntegrationEvents;

/// <summary>
/// Keeps Analytics' copy of shows, episodes, announced seasons and cast current from the catalog.
/// </summary>
public sealed class CatalogEventHandlers(AnalyticsContext db, TimeProvider time) :
    IIntegrationEventHandler<ShowAddedIntegrationEvent>,
    IIntegrationEventHandler<ShowUpdatedIntegrationEvent>,
    IIntegrationEventHandler<PeopleCareersUpdatedIntegrationEvent>,
    IIntegrationEventHandler<PeopleCastCreditsUpdatedIntegrationEvent>,
    IIntegrationEventHandler<ShowStatusChangedIntegrationEvent>,
    IIntegrationEventHandler<EpisodesScheduledIntegrationEvent>,
    IIntegrationEventHandler<SeasonAnnouncedIntegrationEvent>
{
    public Task HandleAsync(ShowAddedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () => UpsertShowAsync(e.CreatedAt.UtcDateTime, e.ShowId, e.Title, e.PosterUrl, e.Status, e.Genres, e.Popularity, e.ExternalRating, e.Cast, e.Creatives, e.NetworkKnown ? e.Network : null, e.NetworkKnown, ct), ct);

    public Task HandleAsync(ShowUpdatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () => UpsertShowAsync(e.CreatedAt.UtcDateTime, e.ShowId, e.Title, e.PosterUrl, e.Status, e.Genres, e.Popularity, e.ExternalRating, e.Cast, e.Creatives, e.NetworkKnown ? e.Network : null, e.NetworkKnown, ct), ct);

    public Task HandleAsync(PeopleCareersUpdatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var ids = e.People.Select(p => p.PersonId).Distinct().ToList();
            var existing = await db.Careers.Where(c => ids.Contains(c.PersonId)).ToDictionaryAsync(c => c.PersonId, ct);
            foreach (var person in e.People.DistinctBy(p => p.PersonId))
            {
                if (!existing.TryGetValue(person.PersonId, out var career))
                {
                    career = new PersonCareerCopy { PersonId = person.PersonId, Name = person.Name };
                    db.Careers.Add(career);
                }

                career.Name = person.Name;
                career.Shows = person.Shows;
                career.Created = person.Created;
                career.ExecutiveProduced = person.ExecutiveProduced;
            }
        }, ct);

    /// <summary>
    /// Each person's roles replace the ones held for them.
    /// </summary>
    public Task HandleAsync(PeopleCastCreditsUpdatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var people = e.People.DistinctBy(p => p.PersonId).ToList();
            var ids = people.Select(p => p.PersonId).ToList();
            var existing = (await db.CastCredits.Where(c => ids.Contains(c.PersonId)).ToListAsync(ct)).ToLookup(c => c.PersonId);
            foreach (var person in people)
            {
                var credits = existing[person.PersonId].ToDictionary(c => c.ShowExternalId);
                foreach (var role in person.Roles.DistinctBy(r => r.ShowExternalId))
                {
                    if (!credits.Remove(role.ShowExternalId, out var credit))
                    {
                        credit = new PersonCastCreditCopy { PersonId = person.PersonId, ShowExternalId = role.ShowExternalId, Title = role.Title };
                        db.CastCredits.Add(credit);
                    }

                    credit.ShowId = role.ShowId;
                    credit.Title = role.Title;
                    credit.PosterUrl = role.PosterUrl;
                    credit.Status = role.Status;
                    credit.Premiered = role.Premiered;
                    credit.Popularity = role.Popularity;
                    credit.Rating = role.Rating;
                    credit.Character = role.Character;
                    credit.Voice = role.Voice;
                }

                // What's left was dropped from the person's credits.
                db.CastCredits.RemoveRange(credits.Values);
            }
        }, ct);

    public Task HandleAsync(ShowStatusChangedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            if (await db.Shows.FindAsync([e.ShowId], ct) is { } show && show.StatusAsOfUtc <= at)
            {
                show.Status = e.NewStatus;
                show.StatusAsOfUtc = at;
                show.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
            }
        }, ct);

    public Task HandleAsync(EpisodesScheduledIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            // The episodes may arrive before their show (for example after a missed ShowAdded).
            if (await db.Shows.FindAsync([e.ShowId], ct) is null)
            {
                db.Shows.Add(new ShowCopy { ShowId = e.ShowId, Title = e.ShowTitle, UpdatedAtUtc = time.GetUtcNow().UtcDateTime });
            }

            var at = e.CreatedAt.UtcDateTime;
            var ids = e.Episodes.Select(x => x.EpisodeId).ToList();
            var existing = await db.Episodes.Where(x => ids.Contains(x.EpisodeId)).ToDictionaryAsync(x => x.EpisodeId, ct);

            foreach (var scheduled in e.Episodes)
            {
                if (!existing.TryGetValue(scheduled.EpisodeId, out var episode))
                {
                    episode = new EpisodeCopy { EpisodeId = scheduled.EpisodeId, ShowId = e.ShowId, Title = scheduled.Title };
                    db.Episodes.Add(episode);
                    existing[scheduled.EpisodeId] = episode;
                }
                else if (episode.AsOfUtc > at)
                {
                    // A newer schedule for it is already here.
                    continue;
                }

                episode.AsOfUtc = at;
                episode.SeasonNumber = scheduled.SeasonNumber;
                episode.EpisodeNumber = scheduled.EpisodeNumber;
                episode.Title = scheduled.Title;
                episode.AirsAtUtc = scheduled.AirsAtUtc;
                episode.RuntimeMinutes = scheduled.RuntimeMinutes;
                episode.ExternalRating = scheduled.ExternalRating;
            }
        }, ct);

    public Task HandleAsync(SeasonAnnouncedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var season = await db.AnnouncedSeasons.FindAsync([e.ShowId, e.SeasonNumber], ct);
            if (season is null)
            {
                db.AnnouncedSeasons.Add(new AnnouncedSeason { ShowId = e.ShowId, SeasonNumber = e.SeasonNumber, PremieresAtUtc = e.PremieresAtUtc, AsOfUtc = at });
            }
            else if (season.AsOfUtc <= at)
            {
                season.PremieresAtUtc = e.PremieresAtUtc;
                season.AsOfUtc = at;
            }
        }, ct);

    private async Task UpsertShowAsync(
        DateTime at, Guid showId, string title, string? posterUrl, ShowStatus status, IReadOnlyList<string> genres, double popularity,
        double? externalRating, IReadOnlyList<CastCredit>? cast, IReadOnlyList<CreativeCredit>? creatives, string? network, bool networkKnown,
        CancellationToken ct)
    {
        var show = await db.Shows.FindAsync([showId], ct);
        if (show is null)
        {
            show = new ShowCopy { ShowId = showId, Title = title };
            db.Shows.Add(show);
        }
        else if (show.AsOfUtc > at)
        {
            // A newer event about the show is already here: this one arrived late.
            return;
        }

        show.AsOfUtc = at;
        show.Title = title;
        show.PosterUrl = posterUrl;
        // Unless a status change sent after this event got here first.
        if (show.StatusAsOfUtc <= at)
        {
            show.Status = status;
            show.StatusAsOfUtc = at;
        }
        show.Genres = genres.ToList();
        show.Popularity = popularity;
        show.ExternalRating = externalRating;
        show.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;

        // Events from before the network was added don't carry it; keep what we have.
        if (networkKnown)
        {
            show.Network = network;
            show.NetworkKnown = true;
        }

        // Likewise for creatives: null in older events.
        if (creatives is not null)
        {
            await db.Creatives.Where(c => c.ShowId == showId).ExecuteDeleteAsync(ct);
            db.Creatives.AddRange(creatives
                .DistinctBy(c => c.PersonId)
                .Select((c, order) => new CreativeCopy { ShowId = showId, PersonId = c.PersonId, Name = c.Name, Roles = c.Roles.ToList(), Order = order }));
            show.CreativesKnown = true;
        }

        // Events published before the cast was added carry none; keep what we have rather than clearing it. The delete
        // runs at once, but inside HandleOnceAsync's transaction, so a failed save rolls it back with the inserts.
        if (cast is not null)
        {
            await db.Cast.Where(c => c.ShowId == showId).ExecuteDeleteAsync(ct);
            db.Cast.AddRange(cast
                .DistinctBy(c => c.Name)
                .Select((c, order) => new CastCopy
                {
                    ShowId = showId,
                    PersonName = c.Name,
                    PersonId = c.PersonId,
                    Character = c.Character,
                    CharacterExternalIds = c.CharacterExternalIds.ToList(),
                    Order = order
                }));
        }
    }

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), apply, ct);
}

/// <summary>
/// Keeps each user's latest rating of shows and episodes. Only aggregates ever leave this service.
/// </summary>
public sealed class RatingEventHandlers(AnalyticsContext db) :
    IIntegrationEventHandler<ShowRatedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatingRemovedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeRatedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeRatingRemovedIntegrationEvent>
{
    public Task HandleAsync(ShowRatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var rating = await db.ShowRatings.FindAsync([e.UserId, e.ShowId], ct);
            if (rating is null)
            {
                // Not one they removed after this was sent (Removals).
                if (!await db.RemovedSinceAsync(Removals.ShowRating, e.UserId, e.ShowId, e.CreatedAt, ct))
                {
                    db.ShowRatings.Add(new UserShowRating { UserId = e.UserId, ShowId = e.ShowId, Stars = e.Stars, RatedAtUtc = at });
                }
            }
            else if (rating.RatedAtUtc <= at)
            {
                (rating.Stars, rating.RatedAtUtc) = (e.Stars, at);
            }
        }, ct);

    public Task HandleAsync(ShowRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            await db.MarkRemovedAsync(Removals.ShowRating, e.UserId, e.ShowId, e.CreatedAt, ct);
            // Not a rating made after the removal was sent.
            if (await db.ShowRatings.FindAsync([e.UserId, e.ShowId], ct) is { } rating && rating.RatedAtUtc <= e.CreatedAt.UtcDateTime)
            {
                db.ShowRatings.Remove(rating);
            }
        }, ct);

    public Task HandleAsync(EpisodeRatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var rating = await db.EpisodeRatings.FindAsync([e.UserId, e.EpisodeId], ct);
            if (rating is null)
            {
                if (!await db.RemovedSinceAsync(Removals.EpisodeRating, e.UserId, e.EpisodeId, e.CreatedAt, ct))
                {
                    db.EpisodeRatings.Add(new UserEpisodeRating { UserId = e.UserId, EpisodeId = e.EpisodeId, ShowId = e.ShowId, Stars = e.Stars, RatedAtUtc = at });
                }
            }
            else if (rating.RatedAtUtc <= at)
            {
                (rating.Stars, rating.RatedAtUtc) = (e.Stars, at);
            }
        }, ct);

    public Task HandleAsync(EpisodeRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            await db.MarkRemovedAsync(Removals.EpisodeRating, e.UserId, e.EpisodeId, e.CreatedAt, ct);
            if (await db.EpisodeRatings.FindAsync([e.UserId, e.EpisodeId], ct) is { } rating && rating.RatedAtUtc <= e.CreatedAt.UtcDateTime)
            {
                db.EpisodeRatings.Remove(rating);
            }
        }, ct);

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<RatingEventHandlers>(e), apply, ct);
}

/// <summary>
/// Keeps each user's watched episodes and follows. Only aggregates ever leave this service.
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
        }, ct);

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<TrackingEventHandlers>(e), apply, ct);
}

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

/// <summary>
/// Keeps the copy of Research's episode notes: each event replaces one show's notes, or every show's (the daily send),
/// unless the copy already has a later read of that show. A note deleted after a daily send was read but before it
/// arrived comes back until the next one.
/// </summary>
public sealed class EpisodeNotesHandler(AnalyticsContext db) : IIntegrationEventHandler<EpisodeNotesChangedIntegrationEvent>
{
    // The inbox name predates the class.event convention; it keys processed rows, so it stays.
    public Task HandleAsync(EpisodeNotesChangedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, nameof(EpisodeNotesHandler), () => ReplaceNotesAsync(e, ct), ct);

    private async Task ReplaceNotesAsync(EpisodeNotesChangedIntegrationEvent e, CancellationToken ct)
    {
        var existing = await db.EpisodeNotes.Where(n => e.ShowId == null || n.ShowId == e.ShowId).ToListAsync(ct);
        var newer = existing.Where(n => n.TakenAtUtc > e.TakenAtUtc).Select(n => n.ShowId).ToHashSet();
        var incoming = e.Notes.Where(n => !newer.Contains(n.ShowId) && (e.ShowId == null || n.ShowId == e.ShowId))
            .DistinctBy(n => n.EpisodeId).ToDictionary(n => n.EpisodeId);
        foreach (var row in existing.Where(n => !newer.Contains(n.ShowId)))
        {
            if (!incoming.Remove(row.EpisodeId, out var note))
            {
                db.EpisodeNotes.Remove(row);
                continue;
            }
            (row.ShowId, row.Mark, row.Reason, row.SourceUrl, row.TakenAtUtc) = (note.ShowId, note.Mark, note.Reason, note.SourceUrl, e.TakenAtUtc);
        }
        db.EpisodeNotes.AddRange(incoming.Values.Select(n => new EpisodeNoteCopy
        {
            EpisodeId = n.EpisodeId,
            ShowId = n.ShowId,
            Mark = n.Mark,
            Reason = n.Reason,
            SourceUrl = n.SourceUrl,
            TakenAtUtc = e.TakenAtUtc
        }));
    }
}

/// <summary>
/// Deletes everything a deleted user left here, in one transaction (account deletion is a promise, and a message is
/// retried only once); the next hourly run drops them from every aggregate.
/// </summary>
public sealed class UserDeletedHandler(AnalyticsContext db) : IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    public Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserDeletedHandler>(e), () => DeleteAsync(e, ct), ct);

    private async Task DeleteAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(e.UserId, ct);
        await db.ShowRatings.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.EpisodeRatings.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Watches.Where(w => w.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Follows.Where(f => f.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Plans.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.UserServices.Where(s => s.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.SeasonCalls.Where(c => c.UserId == e.UserId).ExecuteDeleteAsync(ct);
        // On either side: the other person loses the result, which is the right way round.
        await db.TasteMatches.Where(m => m.InviterUserId == e.UserId || m.FriendUserId == e.UserId).ExecuteDeleteAsync(ct);
    }
}
