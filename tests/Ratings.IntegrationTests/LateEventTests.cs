using Microsoft.EntityFrameworkCore;
using Ratings.API.IntegrationEvents;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;

namespace Ratings.IntegrationTests;

/// <summary>
/// Events don't always arrive in the order they were sent. Ratings' copy of who has watched what (which decides
/// whether a comment's spoilers are shown) goes by when an event was sent.
/// </summary>
public sealed class LateEventTests(RatingsDatabase database) : IClassFixture<RatingsDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string user = $"user-{Guid.NewGuid():N}";
    private readonly Guid show = Guid.NewGuid();
    private readonly Guid episode = Guid.NewGuid();

    // An event sent so many minutes after the start.
    private static T At<T>(T e, int minutes) where T : IntegrationEvent => e with { CreatedAt = Start.AddMinutes(minutes) };

    private async Task<bool> WatchedAsync(params IntegrationEvent[] inOrderOfArrival)
    {
        foreach (var e in inOrderOfArrival)
        {
            await using var db = database.Context();
            await (e switch
            {
                EpisodeWatchedIntegrationEvent x => new EpisodeWatchedHandler(db).HandleAsync(x, Ct),
                EpisodeUnwatchedIntegrationEvent x => new EpisodeUnwatchedHandler(db).HandleAsync(x, Ct),
                TrackingSnapshotIntegrationEvent x => new TrackingSnapshotHandler(db).HandleAsync(x, Ct),
                _ => throw new NotSupportedException(e.GetType().Name)
            });
        }
        await using var read = database.Context();
        return await read.WatchedEpisodes.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct);
    }

    [Fact]
    public async Task An_older_unwatch_that_arrives_late_does_not_undo_watching_again()
    {
        Assert.True(await WatchedAsync(
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 1), At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 3),
            At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 2)));

        // In order, it still does.
        Assert.False(await WatchedAsync(At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 4)));
    }

    [Fact]
    public async Task An_episode_unmarked_is_not_put_back_by_an_older_event_or_snapshot()
    {
        Assert.False(await WatchedAsync(
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 1), At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 3),
            // Sent, and taken, at minute 2, when it was still marked.
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 2),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(2), [], [new SnapshotWatch(show, episode, Start.AddMinutes(1))])));

        // A snapshot taken after it was unmarked that lists it again (marked once more, the event lost) does.
        Assert.True(await WatchedAsync(
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(5), [], [new SnapshotWatch(show, episode, Start.AddMinutes(4))])));
    }
}
