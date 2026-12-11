using System.Security.Claims;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Catalog.IntegrationTests;

/// <summary>
/// Favourite-character votes as they run on Postgres: the vote is one upsert, the counts and the reader's own pick
/// come from one grouped query, a vote needs a watch and goes with it, the show it counts towards is the one the
/// watch names, and only someone in that show's cast can be voted for.
/// </summary>
public sealed class CharacterVotesTests(CatalogDatabase database) : IClassFixture<CatalogDatabase>, IAsyncLifetime
{
    private readonly Guid show = Guid.NewGuid();
    private readonly Guid episode = Guid.NewGuid();
    private readonly Guid athena = Guid.NewGuid();
    private readonly Guid hen = Guid.NewGuid();
    private readonly Guid buck = Guid.NewGuid();

    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private static ClaimsPrincipal As(string userId) => new(new ClaimsIdentity([new Claim("sub", userId)], "test"));

    /// <summary>
    /// The test's own show, with the three people above as its cast.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        await using var db = database.Context();
        db.Shows.Add(new Show { Id = show, Source = "test", ExternalId = show.ToString("N"), Title = "9-1-1" });
        foreach (var person in new[] { athena, hen, buck })
        {
            db.People.Add(new Person { Id = person, Name = $"Person {person:N}" });
            db.Cast.Add(new CastMember { ShowId = show, PersonId = person });
        }
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<string> WatcherAsync(Guid? ofEpisode = null, Guid? inShow = null)
    {
        var user = NewUser();
        await WatchAsync(user, ofEpisode ?? episode, inShow ?? show);
        return user;
    }

    private async Task WatchAsync(string user, Guid ofEpisode, Guid inShow)
    {
        await using var db = database.Context();
        db.WatchedEpisodes.Add(new WatchedEpisode { UserId = user, EpisodeId = ofEpisode, ShowId = inShow, WatchedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<object> VoteAsync(string user, Guid person, Guid? ofEpisode = null)
    {
        await using var db = database.Context();
        var result = await CharacterVotesApi.VoteAsync(ofEpisode ?? episode, new CharacterVoteRequest(person), As(user), db, TimeProvider.System, Ct);
        return result.Result;
    }

    private async Task<EpisodeCharacterVotesDto> VotesAsync(string user, Guid? ofEpisode = null)
    {
        await using var db = database.Context();
        return (await CharacterVotesApi.GetEpisodeVotesAsync(ofEpisode ?? episode, As(user), db, Ct)).Value!;
    }

    [Fact]
    public async Task A_vote_is_counted_and_comes_back_as_the_voters_own()
    {
        var (me, other) = (await WatcherAsync(), await WatcherAsync());

        var mine = Assert.IsType<Ok<EpisodeCharacterVotesDto>>(await VoteAsync(me, athena)).Value!;
        await VoteAsync(other, hen);
        await VoteAsync(await WatcherAsync(), hen);

        Assert.Equal((false, 1, athena), (mine.Locked, mine.Total, mine.Mine!.Value));
        var seen = await VotesAsync(me);
        Assert.Equal(3, seen.Total);
        // Most votes first.
        Assert.Equal([(hen, 2), (athena, 1)], seen.Counts.Select(c => (c.PersonId, c.Votes)));
        Assert.Equal(athena, seen.Mine);
        Assert.Equal(hen, (await VotesAsync(other)).Mine);
    }

    [Fact]
    public async Task Voting_again_changes_the_vote_and_does_not_add_one()
    {
        var me = await WatcherAsync();

        await VoteAsync(me, athena);
        var changed = Assert.IsType<Ok<EpisodeCharacterVotesDto>>(await VoteAsync(me, buck)).Value!;

        Assert.Equal(buck, changed.Mine);
        await using var db = database.Context();
        Assert.Equal(buck, Assert.Single(await db.CharacterVotes.Where(v => v.UserId == me).ToListAsync(Ct)).PersonId);
    }

    [Fact]
    public async Task Someone_who_has_not_watched_the_episode_sees_nothing_and_cannot_vote()
    {
        var (me, watcher) = (NewUser(), await WatcherAsync());
        await VoteAsync(watcher, athena);

        var locked = await VotesAsync(me);

        Assert.Equal((true, 0), (locked.Locked, locked.Total));
        Assert.Empty(locked.Counts);
        Assert.IsType<Conflict<string>>(await VoteAsync(me, athena));
    }

    [Fact]
    public async Task A_vote_counts_towards_the_show_the_watch_names()
    {
        var me = await WatcherAsync();

        await VoteAsync(me, athena);

        await using var db = database.Context();
        Assert.Equal(show, (await db.CharacterVotes.SingleAsync(v => v.UserId == me, Ct)).ShowId);
    }

    [Fact]
    public async Task A_show_with_nobody_in_its_cast_takes_no_votes()
    {
        var me = await WatcherAsync(Guid.NewGuid(), inShow: Guid.NewGuid());

        await using var db = database.Context();
        var watched = await db.WatchedEpisodes.SingleAsync(w => w.UserId == me, Ct);
        Assert.IsType<ValidationProblem>(await VoteAsync(me, athena, ofEpisode: watched.EpisodeId));
    }

    [Fact]
    public async Task A_vote_made_while_the_episode_is_being_unwatched_does_not_outlive_the_watch()
    {
        var me = await WatcherAsync();
        await using var unwatching = database.Context();
        await using var unwatch = await unwatching.Database.BeginTransactionAsync(Ct);
        await unwatching.WatchedEpisodes.Where(w => w.UserId == me).ExecuteDeleteAsync(Ct);

        // The vote has read the watch, and waits on it; the unwatch then goes through.
        var vote = VoteAsync(me, athena);
        while (await unwatching.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from pg_locks where not granted").SingleAsync(Ct) == 0)
        {
            Assert.False(vote.IsCompleted);
            await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
        }
        await unwatch.CommitAsync(Ct);

        Assert.IsType<Conflict<string>>(await vote);
        await using var db = database.Context();
        Assert.False(await db.CharacterVotes.AnyAsync(v => v.UserId == me, Ct));
    }

    [Fact]
    public async Task Someone_outside_the_shows_cast_cannot_be_voted_for()
    {
        var me = await WatcherAsync();

        Assert.IsType<ValidationProblem>(await VoteAsync(me, Guid.NewGuid()));

        await using var db = database.Context();
        Assert.False(await db.CharacterVotes.AnyAsync(v => v.UserId == me, Ct));
    }

    [Fact]
    public async Task Taking_a_vote_back_removes_it()
    {
        var me = await WatcherAsync();
        await VoteAsync(me, athena);

        await using var db = database.Context();
        var after = (await CharacterVotesApi.RemoveVoteAsync(episode, As(me), db, Ct)).Value!;

        Assert.Null(after.Mine);
        Assert.DoesNotContain(after.Counts, c => c.PersonId == athena);
        Assert.False(await db.CharacterVotes.AnyAsync(v => v.UserId == me, Ct));
    }

    [Fact]
    public async Task Unwatching_an_episode_takes_the_vote_with_it_and_keeps_the_rest()
    {
        var kept = Guid.NewGuid();
        var me = await WatcherAsync();
        await WatchAsync(me, kept, show);
        await VoteAsync(me, athena);
        await VoteAsync(me, hen, ofEpisode: kept);

        await using (var db = database.Context())
        {
            await db.WatchedEpisodes.Where(w => w.UserId == me && w.EpisodeId == episode).ExecuteDeleteAsync(Ct);
        }

        await using var check = database.Context();
        Assert.Equal(kept, Assert.Single(await check.CharacterVotes.Where(v => v.UserId == me).ToListAsync(Ct)).EpisodeId);
    }

    [Fact]
    public async Task A_shows_favourites_are_its_most_voted_for_cast_across_its_episodes()
    {
        var (second, departed) = (Guid.NewGuid(), Guid.NewGuid());
        await VoteAsync(await WatcherAsync(), athena);
        await VoteAsync(await WatcherAsync(), hen);
        await VoteAsync(await WatcherAsync(second), hen, ofEpisode: second);
        // Someone who has since left the cast: counted in the total, not given a place.
        await using (var cast = database.Context())
        {
            cast.People.Add(new Person { Id = departed, Name = "Departed" });
            cast.Cast.Add(new CastMember { ShowId = show, PersonId = departed });
            await cast.SaveChangesAsync(Ct);
        }
        await VoteAsync(await WatcherAsync(second), departed, ofEpisode: second);
        await using (var cast = database.Context())
        {
            await cast.Cast.Where(c => c.PersonId == departed).ExecuteDeleteAsync(Ct);
        }

        await using var db = database.Context();
        var totals = (await CharacterVotesApi.GetShowVotesAsync(show, db, Ct)).Value!;

        Assert.Equal(4, totals.Total);
        Assert.Equal([(hen, 2), (athena, 1)], totals.Top.Select(c => (c.PersonId, c.Votes)));
    }
}
