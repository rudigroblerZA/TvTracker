using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Notifications.Data;
using Recommendations.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Privacy.IntegrationTests;

/// <summary>
/// Events don't always arrive in the order they were sent. Recommendations' and Notifications' copies go by when an
/// event was sent, so one that arrives late doesn't undo something newer. (Analytics' and Social's own test projects
/// hold theirs; these two services have none with a database, and this project has every service's.)
/// </summary>
public sealed class LateEventTests(PostgresServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string user = $"user-{Guid.NewGuid():N}";
    private readonly Guid show = Guid.NewGuid();

    private static T At<T>(T e, int minutes) where T : IntegrationEvent => e with { CreatedAt = Start.AddMinutes(minutes) };

    private async Task<DbContextOptions<T>> DatabaseAsync<T>(Func<DbContextOptions<T>, T> create) where T : DbContext
    {
        var options = new DbContextOptionsBuilder<T>().UseNpgsql(await server.CreateDatabaseAsync()).Options;
        await using var db = create(options);
        await db.Database.MigrateAsync(Ct);
        return options;
    }

    private async Task<UserShowSignal> SignalAsync(DbContextOptions<RecommendationsContext> options, params IntegrationEvent[] inOrderOfArrival)
    {
        foreach (var e in inOrderOfArrival)
        {
            await using var db = new RecommendationsContext(options);
            var store = new Recommendations.API.Services.RecommendationStore(db, new Recommendations.API.Services.RecommendationEngine(db), new FakeTimeProvider());
            var (signals, snapshots) = (new Recommendations.API.IntegrationEvents.UserSignalHandler(db, store), new Recommendations.API.IntegrationEvents.SnapshotHandler(db, store));
            await (e switch
            {
                ShowFollowedIntegrationEvent x => signals.HandleAsync(x, Ct),
                ShowUnfollowedIntegrationEvent x => signals.HandleAsync(x, Ct),
                ShowRatedIntegrationEvent x => signals.HandleAsync(x, Ct),
                ShowRatingRemovedIntegrationEvent x => signals.HandleAsync(x, Ct),
                EpisodeWatchedIntegrationEvent x => signals.HandleAsync(x, Ct),
                EpisodeUnwatchedIntegrationEvent x => signals.HandleAsync(x, Ct),
                TrackingSnapshotIntegrationEvent x => snapshots.HandleAsync(x, Ct),
                RatingsSnapshotIntegrationEvent x => snapshots.HandleAsync(x, Ct),
                _ => throw new NotSupportedException(e.GetType().Name)
            });
        }
        await using var read = new RecommendationsContext(options);
        return await read.Signals.AsNoTracking().SingleAsync(s => s.UserId == user && s.ShowId == show, Ct);
    }

    [Fact]
    public async Task Recommendations_keeps_the_follow_and_rating_sent_last()
    {
        var options = await DatabaseAsync<RecommendationsContext>(o => new RecommendationsContext(o));

        var signal = await SignalAsync(options,
            At(new ShowUnfollowedIntegrationEvent(user, show), 2), At(new ShowFollowedIntegrationEvent(user, show), 1),
            At(new ShowRatedIntegrationEvent(user, show, 9), 4), At(new ShowRatingRemovedIntegrationEvent(user, show), 3));

        Assert.False(signal.Followed);
        Assert.Equal(9, signal.Rating);
    }

    [Fact]
    public async Task Recommendations_snapshot_leaves_a_signal_changed_after_it_was_taken()
    {
        var options = await DatabaseAsync<RecommendationsContext>(o => new RecommendationsContext(o));

        var signal = await SignalAsync(options,
            At(new ShowRatedIntegrationEvent(user, show, 9), 5),
            // Taken at minute 3, when the rating was still 4; and one taken later, which does count.
            new RatingsSnapshotIntegrationEvent(user, Start.AddMinutes(3), [new SnapshotShowRating(show, 4, Start.AddMinutes(1))], []));
        Assert.Equal(9, signal.Rating);

        signal = await SignalAsync(options, new RatingsSnapshotIntegrationEvent(user, Start.AddMinutes(8), [new SnapshotShowRating(show, 6, Start.AddMinutes(7))], []));
        Assert.Equal(6, signal.Rating);
    }

    [Fact]
    public async Task Recommendations_counts_each_watched_episode_once()
    {
        var options = await DatabaseAsync<RecommendationsContext>(o => new RecommendationsContext(o));
        var (one, two, three) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var signal = await SignalAsync(options,
            At(new EpisodeWatchedIntegrationEvent(user, show, [one, two]), 1),
            // Watched again, in an event of its own: the two it repeats add nothing.
            At(new EpisodeWatchedIntegrationEvent(user, show, [one, two, three]), 2));
        Assert.Equal(3, signal.EpisodesWatched);

        signal = await SignalAsync(options,
            At(new EpisodeUnwatchedIntegrationEvent(user, show, three), 3),
            // Said twice, and once for an episode that was never marked: neither takes anything off.
            At(new EpisodeUnwatchedIntegrationEvent(user, show, three), 4),
            At(new EpisodeUnwatchedIntegrationEvent(user, show, Guid.NewGuid()), 4),
            // An older unwatch arriving after the episode was watched again leaves it.
            At(new EpisodeUnwatchedIntegrationEvent(user, show, two), 1));
        Assert.Equal(2, signal.EpisodesWatched);
    }

    [Fact]
    public async Task Recommendations_snapshot_repairs_the_watched_episodes_and_their_count()
    {
        var options = await DatabaseAsync<RecommendationsContext>(o => new RecommendationsContext(o));
        var (lost, gone, later) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var signal = await SignalAsync(options,
            At(new EpisodeWatchedIntegrationEvent(user, show, [gone]), 1),
            At(new EpisodeWatchedIntegrationEvent(user, show, [later]), 5),
            // Taken at minute 3: it has an episode whose event was lost, and not the one whose unwatch was lost.
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(3), [], [new SnapshotWatch(show, lost, Start.AddMinutes(2))]));

        // The lost one and the one watched after the snapshot was taken.
        Assert.Equal(2, signal.EpisodesWatched);
        await using var db = new RecommendationsContext(options);
        Assert.Equal(new[] { lost, later }.Order(), (await db.Watches.Where(w => w.UserId == user).Select(w => w.EpisodeId).ToListAsync(Ct)).Order());
    }

    [Fact]
    public async Task Recommendations_still_counts_down_for_a_member_from_before_rows_were_kept()
    {
        var options = await DatabaseAsync<RecommendationsContext>(o => new RecommendationsContext(o));
        await using (var seed = new RecommendationsContext(options))
        {
            // As every signal was before this: a count, and no rows behind it.
            seed.Signals.Add(new UserShowSignal { UserId = user, ShowId = show, EpisodesWatched = 4, UpdatedAtUtc = Start.UtcDateTime });
            await seed.SaveChangesAsync(Ct);
        }

        var signal = await SignalAsync(options, At(new EpisodeUnwatchedIntegrationEvent(user, show, Guid.NewGuid()), 1));
        Assert.Equal(3, signal.EpisodesWatched);

        // And still does once something new is watched, which gives the show its first row: three counted without rows
        // and one with. Unwatching one of the three takes one off; so does unwatching the new one; nothing after that
        // does, for an episode there is no row of, once the count is down to the rows.
        var watched = Guid.NewGuid();
        signal = await SignalAsync(options, At(new EpisodeWatchedIntegrationEvent(user, show, [watched]), 2),
            At(new EpisodeUnwatchedIntegrationEvent(user, show, Guid.NewGuid()), 3));
        Assert.Equal(3, signal.EpisodesWatched);
        // An unwatch of the new one sent before it was watched, arriving late, takes nothing off: its row is newer.
        signal = await SignalAsync(options, At(new EpisodeUnwatchedIntegrationEvent(user, show, watched), 1));
        Assert.Equal(3, signal.EpisodesWatched);
        signal = await SignalAsync(options, At(new EpisodeUnwatchedIntegrationEvent(user, show, watched), 4));
        Assert.Equal(2, signal.EpisodesWatched);
    }

    private async Task<bool> FollowsAsync(DbContextOptions<NotificationsContext> options, params IntegrationEvent[] inOrderOfArrival)
    {
        foreach (var e in inOrderOfArrival)
        {
            await using var db = new NotificationsContext(options);
            var handler = new Notifications.API.IntegrationEvents.UserEventHandlers(db,
                new Notifications.API.Services.NotificationHubPush(db, new ConfigurationBuilder().Build(), NullLogger<Notifications.API.Services.NotificationHubPush>.Instance),
                new FakeTimeProvider());
            await (e switch
            {
                ShowFollowedIntegrationEvent x => handler.HandleAsync(x, Ct),
                ShowUnfollowedIntegrationEvent x => handler.HandleAsync(x, Ct),
                TrackingSnapshotIntegrationEvent x => handler.HandleAsync(x, Ct),
                UserProfileUpdatedIntegrationEvent x => handler.HandleAsync(x, Ct),
                _ => throw new NotSupportedException(e.GetType().Name)
            });
        }
        await using var read = new NotificationsContext(options);
        return await read.Followers.AnyAsync(f => f.UserId == user && f.ShowId == show, Ct);
    }

    [Fact]
    public async Task Notifications_keeps_a_follower_who_followed_again_after_a_late_unfollow()
    {
        var options = await DatabaseAsync<NotificationsContext>(o => new NotificationsContext(o));

        Assert.True(await FollowsAsync(options, At(new ShowFollowedIntegrationEvent(user, show), 1), At(new ShowFollowedIntegrationEvent(user, show), 3),
            At(new ShowUnfollowedIntegrationEvent(user, show), 2)));
        // In order, an unfollow still removes them.
        Assert.False(await FollowsAsync(options, At(new ShowUnfollowedIntegrationEvent(user, show), 4)));
    }

    [Fact]
    public async Task Notifications_repairs_followers_from_a_snapshot()
    {
        var options = await DatabaseAsync<NotificationsContext>(o => new NotificationsContext(o));
        var (left, joinedLater) = (Guid.NewGuid(), Guid.NewGuid());

        // A follow whose unfollow was lost, a follow made after the snapshot was taken, and (the test's own show) a
        // follow whose event was lost.
        Assert.True(await FollowsAsync(options,
            At(new ShowFollowedIntegrationEvent(user, left), 1), At(new ShowFollowedIntegrationEvent(user, joinedLater), 5),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(3), [new SnapshotFollow(show, Start.AddMinutes(2))], [])));

        await using var db = new NotificationsContext(options);
        Assert.Equal(new[] { show, joinedLater }.Order(), (await db.Followers.Where(f => f.UserId == user).Select(f => f.ShowId).ToListAsync(Ct)).Order());
    }

    [Fact]
    public async Task Notifications_snapshot_does_not_bring_back_a_show_unfollowed_after_it_was_taken()
    {
        var options = await DatabaseAsync<NotificationsContext>(o => new NotificationsContext(o));

        // Followed at minute 1, the snapshot taken at minute 3, unfollowed at minute 4: and the unfollow arrives first.
        Assert.False(await FollowsAsync(options,
            At(new ShowFollowedIntegrationEvent(user, show), 1), At(new ShowUnfollowedIntegrationEvent(user, show), 4),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(3), [new SnapshotFollow(show, Start.AddMinutes(1))], [])));

        // Nor does a follow sent before the unfollow that arrives after it.
        Assert.False(await FollowsAsync(options, At(new ShowFollowedIntegrationEvent(user, show), 2)));

        // A later snapshot that still lists it (followed again, and that event lost) does bring it back.
        Assert.True(await FollowsAsync(options,
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(9), [new SnapshotFollow(show, Start.AddMinutes(8))], [])));
    }

    [Fact]
    public async Task Recommendations_snapshot_does_not_bring_back_an_episode_unwatched_after_it_was_taken()
    {
        var options = await DatabaseAsync<RecommendationsContext>(o => new RecommendationsContext(o));
        var (kept, unwatched) = (Guid.NewGuid(), Guid.NewGuid());

        var signal = await SignalAsync(options,
            At(new EpisodeWatchedIntegrationEvent(user, show, [kept, unwatched]), 1),
            At(new EpisodeUnwatchedIntegrationEvent(user, show, unwatched), 4),
            // Taken at minute 3, when both were still marked.
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(3), [],
                [new SnapshotWatch(show, kept, Start.AddMinutes(1)), new SnapshotWatch(show, unwatched, Start.AddMinutes(1))]),
            // And a mark sent before the unwatch that arrives after it.
            At(new EpisodeWatchedIntegrationEvent(user, show, [unwatched]), 2));

        Assert.Equal(1, signal.EpisodesWatched);
        await using var db = new RecommendationsContext(options);
        Assert.Equal([kept], await db.Watches.Where(w => w.UserId == user).Select(w => w.EpisodeId).ToListAsync(Ct));
    }

    [Fact]
    public async Task Notifications_keeps_the_time_zone_sent_last()
    {
        var options = await DatabaseAsync<NotificationsContext>(o => new NotificationsContext(o));

        await FollowsAsync(options, At(new UserProfileUpdatedIntegrationEvent(user, "A", null, "Africa/Johannesburg", "ZA", "en"), 2),
            At(new UserProfileUpdatedIntegrationEvent(user, "A", null, "Europe/London", "GB", "en"), 1));

        await using var db = new NotificationsContext(options);
        Assert.Equal("Africa/Johannesburg", (await db.Preferences.AsNoTracking().SingleAsync(p => p.UserId == user, Ct)).TimeZone);
    }
}
