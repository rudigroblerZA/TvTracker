using Analytics.Worker.IntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;

namespace Analytics.IntegrationTests;

/// <summary>
/// Events don't always arrive in the order they were sent. Analytics' copies go by when an event was sent, so one that
/// arrives late doesn't undo something newer, and nothing arrives for a member who has been deleted.
/// </summary>
public sealed class LateEventTests(AnalyticsDatabase database) : IClassFixture<AnalyticsDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string user = $"user-{Guid.NewGuid():N}";
    private readonly Guid show = Guid.NewGuid();
    private readonly Guid episode = Guid.NewGuid();

    // An event sent so many minutes after the start.
    private static T At<T>(T e, int minutes) where T : IntegrationEvent => e with { CreatedAt = Start.AddMinutes(minutes) };

    private async Task ApplyAsync(params IntegrationEvent[] inOrderOfArrival)
    {
        foreach (var e in inOrderOfArrival)
        {
            await using var db = database.Context();
            await (e switch
            {
                ShowRatedIntegrationEvent x => new RatingEventHandlers(db).HandleAsync(x, Ct),
                ShowRatingRemovedIntegrationEvent x => new RatingEventHandlers(db).HandleAsync(x, Ct),
                EpisodeRatedIntegrationEvent x => new RatingEventHandlers(db).HandleAsync(x, Ct),
                EpisodeRatingRemovedIntegrationEvent x => new RatingEventHandlers(db).HandleAsync(x, Ct),
                RatingsSnapshotIntegrationEvent x => new SnapshotHandlers(db, NullLogger<SnapshotHandlers>.Instance).HandleAsync(x, Ct),
                TrackingSnapshotIntegrationEvent x => new SnapshotHandlers(db, NullLogger<SnapshotHandlers>.Instance).HandleAsync(x, Ct),
                EpisodeWatchedIntegrationEvent x => new TrackingEventHandlers(db).HandleAsync(x, Ct),
                EpisodeUnwatchedIntegrationEvent x => new TrackingEventHandlers(db).HandleAsync(x, Ct),
                ShowFollowedIntegrationEvent x => new TrackingEventHandlers(db).HandleAsync(x, Ct),
                ShowUnfollowedIntegrationEvent x => new TrackingEventHandlers(db).HandleAsync(x, Ct),
                ShowUpdatedIntegrationEvent x => new CatalogEventHandlers(db, new FakeTimeProvider()).HandleAsync(x, Ct),
                ShowStatusChangedIntegrationEvent x => new CatalogEventHandlers(db, new FakeTimeProvider()).HandleAsync(x, Ct),
                EpisodesScheduledIntegrationEvent x => new CatalogEventHandlers(db, new FakeTimeProvider()).HandleAsync(x, Ct),
                SeasonAnnouncedIntegrationEvent x => new CatalogEventHandlers(db, new FakeTimeProvider()).HandleAsync(x, Ct),
                ShowNanogenresChangedIntegrationEvent x => new CatalogEventHandlers(db, new FakeTimeProvider()).HandleAsync(x, Ct),
                UserDeletedIntegrationEvent x => new UserDeletedHandler(db).HandleAsync(x, Ct),
                _ => throw new NotSupportedException(e.GetType().Name)
            });
        }
    }

    private async Task<int?> StarsAsync()
    {
        await using var db = database.Context();
        return (await db.ShowRatings.AsNoTracking().SingleOrDefaultAsync(r => r.UserId == user && r.ShowId == show, Ct))?.Stars;
    }

    [Fact]
    public async Task An_older_rating_that_arrives_late_does_not_replace_a_newer_one()
    {
        await ApplyAsync(At(new ShowRatedIntegrationEvent(user, show, 9), 2), At(new ShowRatedIntegrationEvent(user, show, 4), 1));

        Assert.Equal(9, await StarsAsync());
    }

    [Fact]
    public async Task An_older_removal_that_arrives_late_does_not_remove_a_newer_rating()
    {
        await ApplyAsync(
            At(new ShowRatedIntegrationEvent(user, show, 9), 2), At(new ShowRatingRemovedIntegrationEvent(user, show), 1),
            At(new EpisodeRatedIntegrationEvent(user, show, episode, 8), 2), At(new EpisodeRatingRemovedIntegrationEvent(user, show, episode), 1));

        Assert.Equal(9, await StarsAsync());
        await using var db = database.Context();
        Assert.Equal(8, (await db.EpisodeRatings.AsNoTracking().SingleAsync(r => r.UserId == user && r.EpisodeId == episode, Ct)).Stars);

        // In order, a removal still removes.
        await ApplyAsync(At(new ShowRatingRemovedIntegrationEvent(user, show), 3));
        Assert.Null(await StarsAsync());
    }

    [Fact]
    public async Task A_ratings_snapshot_keeps_a_rating_changed_after_it_was_taken()
    {
        var gone = Guid.NewGuid();
        await ApplyAsync(
            At(new ShowRatedIntegrationEvent(user, gone, 5), 1),
            At(new ShowRatedIntegrationEvent(user, show, 9), 5),
            // Taken at minute 3: it has the old stars for the show, and the other rating had been removed by then.
            new RatingsSnapshotIntegrationEvent(user, Start.AddMinutes(3), [new SnapshotShowRating(show, 4, Start.AddMinutes(1))], []));

        Assert.Equal(9, await StarsAsync());
        await using var db = database.Context();
        Assert.False(await db.ShowRatings.AnyAsync(r => r.UserId == user && r.ShowId == gone, Ct));
    }

    [Fact]
    public async Task An_older_unfollow_or_unwatch_that_arrives_late_does_not_undo_doing_it_again()
    {
        await ApplyAsync(
            At(new ShowFollowedIntegrationEvent(user, show), 1), At(new ShowFollowedIntegrationEvent(user, show), 3),
            At(new ShowUnfollowedIntegrationEvent(user, show), 2),
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 1), At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 3),
            At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 2));

        await using (var db = database.Context())
        {
            Assert.True(await db.Follows.AnyAsync(f => f.UserId == user && f.ShowId == show, Ct));
            Assert.True(await db.Watches.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct));
        }

        // In order, they still undo.
        await ApplyAsync(At(new ShowUnfollowedIntegrationEvent(user, show), 4), At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 4));
        await using var after = database.Context();
        Assert.False(await after.Follows.AnyAsync(f => f.UserId == user && f.ShowId == show, Ct));
        Assert.False(await after.Watches.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct));
    }

    [Fact]
    public async Task What_a_member_took_back_is_not_put_back_by_an_older_event_or_snapshot()
    {
        // Each done at minute 1 and taken back at minute 3.
        await ApplyAsync(
            At(new ShowFollowedIntegrationEvent(user, show), 1), At(new ShowUnfollowedIntegrationEvent(user, show), 3),
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 1), At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 3),
            At(new ShowRatedIntegrationEvent(user, show, 9), 1), At(new ShowRatingRemovedIntegrationEvent(user, show), 3),
            At(new EpisodeRatedIntegrationEvent(user, show, episode, 8), 1), At(new EpisodeRatingRemovedIntegrationEvent(user, show, episode), 3));

        // Then word from minute 2 arrives: events sent then, and snapshots taken then that still list all four.
        await ApplyAsync(
            At(new ShowFollowedIntegrationEvent(user, show), 2),
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 2),
            At(new ShowRatedIntegrationEvent(user, show, 4), 2),
            At(new EpisodeRatedIntegrationEvent(user, show, episode, 4), 2),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(2), [new SnapshotFollow(show, Start.AddMinutes(1))],
                [new SnapshotWatch(show, episode, Start.AddMinutes(1))]),
            new RatingsSnapshotIntegrationEvent(user, Start.AddMinutes(2), [new SnapshotShowRating(show, 9, Start.AddMinutes(1))],
                [new SnapshotEpisodeRating(show, episode, 8, Start.AddMinutes(1))]));

        await using (var db = database.Context())
        {
            Assert.False(await db.Follows.AnyAsync(f => f.UserId == user, Ct));
            Assert.False(await db.Watches.AnyAsync(w => w.UserId == user, Ct));
            Assert.False(await db.ShowRatings.AnyAsync(r => r.UserId == user, Ct));
            Assert.False(await db.EpisodeRatings.AnyAsync(r => r.UserId == user, Ct));
        }

        // Doing it again afterwards counts, from an event or from a snapshot taken later.
        await ApplyAsync(
            At(new ShowFollowedIntegrationEvent(user, show), 4),
            At(new ShowRatedIntegrationEvent(user, show, 7), 4),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(5), [new SnapshotFollow(show, Start.AddMinutes(4))],
                [new SnapshotWatch(show, episode, Start.AddMinutes(4))]),
            new RatingsSnapshotIntegrationEvent(user, Start.AddMinutes(5), [new SnapshotShowRating(show, 7, Start.AddMinutes(4))],
                [new SnapshotEpisodeRating(show, episode, 6, Start.AddMinutes(4))]));

        await using var after = database.Context();
        Assert.True(await after.Follows.AnyAsync(f => f.UserId == user && f.ShowId == show, Ct));
        Assert.True(await after.Watches.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct));
        Assert.Equal(7, await StarsAsync());
        Assert.Equal(6, (await after.EpisodeRatings.AsNoTracking().SingleAsync(r => r.UserId == user && r.EpisodeId == episode, Ct)).Stars);
    }

    private ShowUpdatedIntegrationEvent Updated(string title, ShowStatus status) =>
        new(show, title, null, status, ["Drama"], [], [], [], 1);

    [Fact]
    public async Task An_older_event_about_a_show_that_arrives_late_does_not_replace_what_a_newer_one_said()
    {
        await ApplyAsync(
            At(Updated("New title", ShowStatus.Airing), 2),
            At(Updated("Old title", ShowStatus.Airing), 1),
            // The status changed after the update was sent, and an older change arrives last.
            At(new ShowStatusChangedIntegrationEvent(show, "New title", ShowStatus.Airing, ShowStatus.Ended), 4),
            At(new ShowStatusChangedIntegrationEvent(show, "New title", ShowStatus.Airing, ShowStatus.Cancelled), 3));

        await using (var db = database.Context())
        {
            var copy = await db.Shows.AsNoTracking().SingleAsync(s => s.ShowId == show, Ct);
            Assert.Equal(("New title", ShowStatus.Ended), (copy.Title, copy.Status));
        }

        // An update sent before the status change, arriving after it: its other news counts, its status doesn't.
        await ApplyAsync(At(Updated("Newest title", ShowStatus.Airing), 3));
        await using var after = database.Context();
        var newest = await after.Shows.AsNoTracking().SingleAsync(s => s.ShowId == show, Ct);
        Assert.Equal(("Newest title", ShowStatus.Ended), (newest.Title, newest.Status));
    }

    [Fact]
    public async Task Older_nanogenres_that_arrive_late_do_not_replace_newer_ones()
    {
        var other = Guid.NewGuid();
        await ApplyAsync(
            At(new ShowNanogenresChangedIntegrationEvent([new ShowNanogenreNames(show, ["Sports comedy"])]), 2),
            // Sent before, arriving after: stale for this show, news for the other.
            At(new ShowNanogenresChangedIntegrationEvent([new ShowNanogenreNames(show, ["Workplace comedy"]), new ShowNanogenreNames(other, ["Nordic noir"])]), 1));

        await using var db = database.Context();
        Assert.Equal(["Sports comedy"], (await db.Nanogenres.AsNoTracking().SingleAsync(n => n.ShowId == show, Ct)).Names);
        Assert.Equal(["Nordic noir"], (await db.Nanogenres.AsNoTracking().SingleAsync(n => n.ShowId == other, Ct)).Names);
    }

    [Fact]
    public async Task An_older_schedule_or_announcement_that_arrives_late_is_left_out()
    {
        var (newer, older) = (Start.AddDays(20), Start.AddDays(10));
        await ApplyAsync(
            At(new EpisodesScheduledIntegrationEvent(show, "A show", [new ScheduledEpisode(episode, 1, 1, "Pilot", newer, 50)]), 2),
            At(new EpisodesScheduledIntegrationEvent(show, "A show", [new ScheduledEpisode(episode, 1, 1, "Pilot", older, 50)]), 1),
            At(new SeasonAnnouncedIntegrationEvent(show, "A show", 2, newer), 2),
            At(new SeasonAnnouncedIntegrationEvent(show, "A show", 2, older), 1));

        await using var db = database.Context();
        Assert.Equal(newer, (await db.Episodes.AsNoTracking().SingleAsync(x => x.EpisodeId == episode, Ct)).AirsAtUtc);
        Assert.Equal(newer, (await db.AnnouncedSeasons.AsNoTracking().SingleAsync(s => s.ShowId == show && s.SeasonNumber == 2, Ct)).PremieresAtUtc);
    }

    [Fact]
    public async Task Nothing_that_arrives_after_a_member_was_deleted_brings_them_back()
    {
        await ApplyAsync(
            At(new ShowFollowedIntegrationEvent(user, show), 1),
            At(new UserDeletedIntegrationEvent(user), 5),
            // Sent before they left, delivered after: a watch, a rating, and yesterday's snapshots of everything.
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 2),
            At(new ShowRatedIntegrationEvent(user, show, 9), 3),
            At(new ShowFollowedIntegrationEvent(user, Guid.NewGuid()), 4),
            new TrackingSnapshotIntegrationEvent(user, Start, [new SnapshotFollow(show, Start)], [new SnapshotWatch(show, episode, Start)]),
            new RatingsSnapshotIntegrationEvent(user, Start, [new SnapshotShowRating(show, 9, Start)], []));

        await using var db = database.Context();
        Assert.False(await db.Follows.AnyAsync(f => f.UserId == user, Ct));
        Assert.False(await db.Watches.AnyAsync(w => w.UserId == user, Ct));
        Assert.False(await db.ShowRatings.AnyAsync(r => r.UserId == user, Ct));
    }
}
