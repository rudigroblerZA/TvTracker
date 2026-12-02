using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Recommendations.API.Services;
using Recommendations.Data;
using TvTracker.Tests;

namespace Recommendations.IntegrationTests;

/// <summary>
/// A member's picks: what is left out, what is ranked first and why, and the stored list built from them.
/// </summary>
public sealed class PicksForAMemberTests(PostgresServer server) : RecommendationsDatabaseTests(server)
{
    private const string Me = "me";

    private async Task<List<ScoredShow>> PicksAsync(int limit = 10)
    {
        await using var db = Context();
        return await new RecommendationEngine(db).ComputeForUserAsync(Me, limit, Ct);
    }

    [Fact]
    public async Task Someone_new_gets_whats_popular()
    {
        var hit = Show("Hit", ["Drama"], popularity: 90);
        var sleeper = Show("Sleeper", ["Comedy"], popularity: 20);
        var dismissed = Show("Dismissed", ["Drama"], popularity: 99);
        await SaveAsync(hit, sleeper, dismissed, new Dismissal { UserId = Me, ShowId = dismissed.ShowId });

        var picks = await PicksAsync();

        Assert.Equal([new ScoredShow(hit.ShowId, 0.9, "Popular right now"), new ScoredShow(sleeper.ShowId, 0.2, "Popular right now")], picks);
    }

    [Fact]
    public async Task What_the_member_follows_has_watched_or_dismissed_is_never_picked()
    {
        var followed = Show("Friends", ["Comedy"]);
        var watched = Show("Frasier", ["Comedy"]);
        var dismissed = Show("Cheers", ["Comedy"]);
        var fresh = Show("Scrubs", ["Comedy"]);
        await SaveAsync(followed, watched, dismissed, fresh,
            Follows(Me, followed),
            new UserShowSignal { UserId = Me, ShowId = watched.ShowId, EpisodesWatched = 3 },
            new Dismissal { UserId = Me, ShowId = dismissed.ShowId });

        Assert.Equal([fresh.ShowId], (await PicksAsync()).Select(p => p.ShowId));
    }

    [Fact]
    public async Task A_show_like_one_the_member_follows_comes_first_and_names_it()
    {
        var friends = Show("Friends", ["Comedy", "Romance"]);
        var alike = Show("Frasier", ["Comedy", "Romance"]);
        var somethingElse = Show("Planet Earth", ["Nature"], ["documentary", "english"], popularity: 100);
        await SaveAsync(friends, alike, somethingElse, Follows(Me, friends));

        var picks = await PicksAsync();

        Assert.Equal([alike.ShowId, somethingElse.ShowId], picks.Select(p => p.ShowId));
        Assert.Equal(["Because you watch Friends", "Recommended for you"], picks.Select(p => p.Reason));
    }

    [Fact]
    public async Task A_show_the_member_rated_low_is_no_reason_to_pick_another_like_it()
    {
        var disliked = Show("Disliked", ["Horror"]);
        var alike = Show("More Horror", ["Horror"]);
        await SaveAsync(disliked, alike, new UserShowSignal { UserId = Me, ShowId = disliked.ShowId, Followed = true, Rating = 1 });

        // Nothing speaks for it: no taste it fits, nobody else's follows, no popularity.
        Assert.Empty(await PicksAsync());
    }

    [Fact]
    public async Task What_others_who_follow_the_same_show_follow_is_picked_for_that()
    {
        var friends = Show("Friends", ["Comedy"]);
        var theirOther = Show("Planet Earth", ["Nature"], ["documentary", "english"]);
        var nobodys = Show("Cosmos", ["Science"], ["documentary", "english"]);
        await SaveAsync(friends, theirOther, nobodys, Follows(Me, friends),
            Follows("ann", friends), Follows("ann", theirOther),
            Follows("ben", friends), Follows("ben", theirOther),
            // Follows the other show without following mine: not someone like me.
            Follows("cat", nobodys));

        var picks = await PicksAsync();

        // The other is still picked, a long way behind, for the language it shares; no taste of the member's is claimed for it.
        Assert.Equal(
            [(theirOther.ShowId, "Popular with people who watch what you watch"), (nobodys.ShowId, "Recommended for you")],
            picks.Select(p => (p.ShowId, p.Reason)));
        Assert.True(picks[0].Score > picks[1].Score + 0.15);
    }

    [Fact]
    public async Task A_show_only_loosely_like_the_members_is_picked_for_the_genre_they_like()
    {
        var friends = Show("Friends", ["Comedy", "Romance", "Friendship", "New York", "Ensemble"], ["scripted"]);
        var loose = Show("Stand-up Night", ["Comedy"], ["variety"]);
        await SaveAsync(friends, loose, Follows(Me, friends));

        Assert.Equal("Because you like Comedy", Assert.Single(await PicksAsync()).Reason);
    }

    [Fact]
    public async Task The_stored_list_is_built_once_in_rank_order_and_replaced_on_a_rebuild()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2031, 5, 6, 7, 8, 9, TimeSpan.Zero));
        var hit = Show("Hit", ["Drama"], popularity: 90);
        var sleeper = Show("Sleeper", ["Comedy"], popularity: 20);
        await SaveAsync(hit, sleeper);

        await using (var db = Context())
        {
            var built = await new RecommendationStore(db, new RecommendationEngine(db), time).GetOrBuildAsync(Me, Ct);
            Assert.Equal([(hit.ShowId, 0), (sleeper.ShowId, 1)], built.Select(r => (r.ShowId, r.Rank)));
            Assert.All(built, r => Assert.Equal(time.GetUtcNow().UtcDateTime, r.ComputedAtUtc));
        }

        // A show that would now come first: the stored list is returned as it was until it is rebuilt.
        var newer = Show("Newer", ["Drama"], popularity: 95);
        await SaveAsync(newer);
        await using (var db = Context())
        {
            var store = new RecommendationStore(db, new RecommendationEngine(db), time);
            Assert.Equal([hit.ShowId, sleeper.ShowId], (await store.GetOrBuildAsync(Me, Ct)).Select(r => r.ShowId));

            await store.RebuildAsync(Me, Ct);
        }

        await using var read = Context();
        var stored = await read.UserRecommendations.AsNoTracking().Where(r => r.UserId == Me).OrderBy(r => r.Rank).ToListAsync(Ct);
        Assert.Equal([(newer.ShowId, 0), (hit.ShowId, 1), (sleeper.ShowId, 2)], stored.Select(r => (r.ShowId, r.Rank)));
    }

    [Fact]
    public async Task Marking_a_member_for_a_rebuild_keeps_one_row_with_the_latest_time()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2031, 5, 6, 7, 8, 9, TimeSpan.Zero));
        for (var i = 0; i < 2; i++)
        {
            await using var db = Context();
            await new RecommendationStore(db, new RecommendationEngine(db), time).MarkDirtyAsync(Me, Ct);
            await db.SaveChangesAsync(Ct);
            time.Advance(TimeSpan.FromMinutes(5));
        }

        await using var read = Context();
        var dirty = Assert.Single(await read.DirtyUsers.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(new DateTime(2031, 5, 6, 7, 13, 9, DateTimeKind.Utc), dirty.MarkedAtUtc);
    }
}
