using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Social.API.IntegrationEvents;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;

namespace Social.IntegrationTests;

/// <summary>
/// Events don't always arrive in the order they were sent. Social's copy of what a member follows, rates and watches,
/// and of their profile, goes by when an event was sent, so one that arrives late doesn't undo something newer.
/// </summary>
public sealed class LateEventTests(SocialDatabase database) : IClassFixture<SocialDatabase>
{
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
            var (state, activity, profiles) = (new UserStateHandlers(db), new ActivityEventHandlers(db), SocialApp.ProfileHandlers(db, new FakeTimeProvider()));
            switch (e)
            {
                case ShowFollowedIntegrationEvent x: await state.HandleAsync(x, Ct); await activity.HandleAsync(x, Ct); break;
                case ShowUnfollowedIntegrationEvent x: await state.HandleAsync(x, Ct); await activity.HandleAsync(x, Ct); break;
                case ShowRatedIntegrationEvent x: await state.HandleAsync(x, Ct); await activity.HandleAsync(x, Ct); break;
                case ShowRatingRemovedIntegrationEvent x: await state.HandleAsync(x, Ct); await activity.HandleAsync(x, Ct); break;
                case EpisodeWatchedIntegrationEvent x: await state.HandleAsync(x, Ct); break;
                case EpisodeUnwatchedIntegrationEvent x: await state.HandleAsync(x, Ct); break;
                case TrackingSnapshotIntegrationEvent x: await state.HandleAsync(x, Ct); await new SharedListHandlers(db).HandleAsync(x, Ct); break;
                case ListSharedIntegrationEvent x: await new SharedListHandlers(db).HandleAsync(x, Ct); break;
                case ListUnsharedIntegrationEvent x: await new SharedListHandlers(db).HandleAsync(x, Ct); break;
                case RatingsSnapshotIntegrationEvent x: await state.HandleAsync(x, Ct); break;
                case UserProfileUpdatedIntegrationEvent x: await profiles.HandleAsync(x, Ct); break;
                case EpisodesScheduledIntegrationEvent x: await new CatalogEventHandlers(db).HandleAsync(x, Ct); break;
                default: throw new NotSupportedException(e.GetType().Name);
            }
        }
    }

    private async Task<UserShow?> ShowAsync()
    {
        await using var db = database.Context();
        return await db.UserShows.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == user && s.ShowId == show, Ct);
    }

    private async Task<List<(string Kind, int? Stars)>> FeedAsync()
    {
        await using var db = database.Context();
        return (await db.Activities.AsNoTracking().Where(a => a.UserId == user).OrderBy(a => a.Kind).ToListAsync(Ct)).Select(a => (a.Kind, a.Stars)).ToList();
    }

    [Fact]
    public async Task An_older_unfollow_that_arrives_late_does_not_undo_following_again()
    {
        await ApplyAsync(At(new ShowFollowedIntegrationEvent(user, show), 1), At(new ShowFollowedIntegrationEvent(user, show), 3),
            At(new ShowUnfollowedIntegrationEvent(user, show), 2));

        Assert.True((await ShowAsync())!.Followed);
        Assert.Contains((ActivityKinds.Followed, null), await FeedAsync());
    }

    [Fact]
    public async Task An_older_follow_that_arrives_late_does_not_undo_an_unfollow()
    {
        await ApplyAsync(At(new ShowUnfollowedIntegrationEvent(user, show), 2), At(new ShowFollowedIntegrationEvent(user, show), 1));

        Assert.False((await ShowAsync())!.Followed);
    }

    [Fact]
    public async Task The_rating_sent_last_stands_whatever_order_they_arrive_in()
    {
        await ApplyAsync(At(new ShowRatedIntegrationEvent(user, show, 9), 3), At(new ShowRatedIntegrationEvent(user, show, 4), 1),
            At(new ShowRatingRemovedIntegrationEvent(user, show), 2));

        Assert.Equal(9, (await ShowAsync())!.Stars);
        Assert.Equal([(ActivityKinds.Rated, 9)], await FeedAsync());

        // And a removal sent last removes, even when the rating it removes arrives after it.
        var other = Guid.NewGuid();
        await ApplyAsync(At(new ShowRatingRemovedIntegrationEvent(user, other), 5), At(new ShowRatedIntegrationEvent(user, other, 7), 4));
        await using var db = database.Context();
        Assert.Null((await db.UserShows.AsNoTracking().SingleAsync(s => s.UserId == user && s.ShowId == other, Ct)).Stars);
    }

    [Fact]
    public async Task An_older_unwatch_that_arrives_late_does_not_undo_watching_again()
    {
        await ApplyAsync(At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 1), At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 3),
            At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 2));

        await using var db = database.Context();
        Assert.True(await db.Watches.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct));
    }

    [Fact]
    public async Task An_episode_unmarked_is_not_put_back_by_an_older_event_or_snapshot()
    {
        await ApplyAsync(At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 1), At(new EpisodeUnwatchedIntegrationEvent(user, show, episode), 3),
            // Sent, and taken, at minute 2, when it was still marked.
            At(new EpisodeWatchedIntegrationEvent(user, show, [episode]), 2),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(2), [], [new SnapshotWatch(show, episode, Start.AddMinutes(1))]));

        await using (var db = database.Context())
        {
            Assert.False(await db.Watches.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct));
        }

        // A snapshot taken after it was unmarked that lists it again (marked once more, the event lost) does.
        await ApplyAsync(new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(5), [], [new SnapshotWatch(show, episode, Start.AddMinutes(4))]));
        await using var after = database.Context();
        Assert.True(await after.Watches.AnyAsync(w => w.UserId == user && w.EpisodeId == episode, Ct));
    }

    [Fact]
    public async Task A_list_unshared_is_not_shared_again_by_an_older_update_or_snapshot()
    {
        var list = Guid.NewGuid();
        async Task<bool> SharedAsync()
        {
            await using var db = database.Context();
            return await db.SharedLists.AnyAsync(l => l.ListId == list, Ct);
        }

        await ApplyAsync(new ListSharedIntegrationEvent(list, user, "Mine", null, [show], Start.AddMinutes(1)),
            new ListUnsharedIntegrationEvent(list, user, Start.AddMinutes(3)),
            // Sent, and taken, at minute 2, when it was still shared.
            new ListSharedIntegrationEvent(list, user, "Mine, renamed", null, [show], Start.AddMinutes(2)),
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(2), [], [], [new SharedListSnapshot(list, "Mine", null, [show], Start.AddMinutes(1))]));
        Assert.False(await SharedAsync());

        // Shared again afterwards: that one counts.
        await ApplyAsync(new ListSharedIntegrationEvent(list, user, "Mine", null, [show], Start.AddMinutes(4)));
        Assert.True(await SharedAsync());
    }

    [Fact]
    public async Task A_snapshot_keeps_what_changed_after_it_was_taken()
    {
        var unfollowed = Guid.NewGuid();
        await ApplyAsync(
            At(new ShowFollowedIntegrationEvent(user, unfollowed), 1), At(new ShowUnfollowedIntegrationEvent(user, unfollowed), 5),
            At(new ShowRatedIntegrationEvent(user, show, 9), 5),
            // Both taken at minute 3: the show was still followed then, and rated 4.
            new TrackingSnapshotIntegrationEvent(user, Start.AddMinutes(3), [new SnapshotFollow(unfollowed, Start.AddMinutes(1))], []),
            new RatingsSnapshotIntegrationEvent(user, Start.AddMinutes(3), [new SnapshotShowRating(show, 4, Start.AddMinutes(1))], []));

        Assert.Equal(9, (await ShowAsync())!.Stars);
        await using var db = database.Context();
        Assert.False((await db.UserShows.AsNoTracking().SingleAsync(s => s.UserId == user && s.ShowId == unfollowed, Ct)).Followed);
    }

    [Fact]
    public async Task An_older_profile_that_arrives_late_does_not_replace_a_newer_name()
    {
        await ApplyAsync(At(new UserProfileUpdatedIntegrationEvent(user, "New name", null, "UTC", "US", "en"), 2),
            At(new UserProfileUpdatedIntegrationEvent(user, "Old name", null, "UTC", "US", "en"), 1));

        await using var db = database.Context();
        Assert.Equal("New name", (await db.Profiles.AsNoTracking().SingleAsync(p => p.UserId == user, Ct)).DisplayName);
    }

    [Fact]
    public async Task An_older_schedule_that_arrives_late_does_not_move_an_air_time_back()
    {
        // The air time is a Plot twist league's lock: moved a week on, it stays moved.
        DateTimeOffset first = Start.AddDays(3), moved = Start.AddDays(10);
        EpisodesScheduledIntegrationEvent Scheduled(DateTimeOffset airs) => new(show, "Severed", [new ScheduledEpisode(episode, 1, 8, "The finale", airs, 50)]);

        await ApplyAsync(At(Scheduled(first), 1), At(Scheduled(moved), 3), At(Scheduled(first), 2));

        await using var db = database.Context();
        var copy = await db.Episodes.AsNoTracking().SingleAsync(e => e.EpisodeId == episode, Ct);
        Assert.Equal((moved, Start.AddMinutes(3).UtcDateTime), (copy.AirsAtUtc, copy.AsOfUtc));
    }
}
