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
    public async Task Notifications_keeps_the_time_zone_sent_last()
    {
        var options = await DatabaseAsync<NotificationsContext>(o => new NotificationsContext(o));

        await FollowsAsync(options, At(new UserProfileUpdatedIntegrationEvent(user, "A", null, "Africa/Johannesburg", "ZA", "en"), 2),
            At(new UserProfileUpdatedIntegrationEvent(user, "A", null, "Europe/London", "GB", "en"), 1));

        await using var db = new NotificationsContext(options);
        Assert.Equal("Africa/Johannesburg", (await db.Preferences.AsNoTracking().SingleAsync(p => p.UserId == user, Ct)).TimeZone);
    }
}
