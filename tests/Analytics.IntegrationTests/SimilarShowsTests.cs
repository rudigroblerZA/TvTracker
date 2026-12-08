using Analytics.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Analytics.IntegrationTests;

/// <summary>
/// "Shows like this": which shows are considered, their order, and the reason each is given.
/// </summary>
public sealed class SimilarShowsTests(PostgresServer server) : RecommendationsDatabaseTests(server)
{
    private async Task<List<ScoredShow>> SimilarAsync(ShowCopy show, int limit = 10)
    {
        await using var db = Context();
        return await new Recommender(db).SimilarAsync(show.ShowId, limit, Ct);
    }

    [Fact]
    public async Task A_show_the_service_hasnt_heard_of_has_none()
    {
        await SaveAsync(Show("Friends", ["Comedy"]));

        Assert.Empty(await SimilarAsync(Show("Unknown", ["Comedy"])));
    }

    [Fact]
    public async Task Shows_sharing_a_genre_or_on_the_providers_list_are_ranked_and_the_rest_left_out()
    {
        var listed = Show("Seinfeld", ["Sitcom"]);
        var sameGenres = Show("Frasier", ["Comedy", "Romance"]);
        var oneGenre = Show("Scrubs", ["Comedy", "Medical"]);
        var unrelated = Show("Planet Earth", ["Nature"], ["documentary", "english"]);
        var friends = Show("Friends", ["Comedy", "Romance"], similar: listed.ShowId);
        await SaveAsync(friends, listed, sameGenres, oneGenre, unrelated);

        var similar = await SimilarAsync(friends);

        // First place on the provider's list outweighs having the same genres.
        Assert.Equal([listed.ShowId, sameGenres.ShowId, oneGenre.ShowId], similar.Select(s => s.ShowId));
        Assert.Equal(["Often watched with Friends", "Also comedy and romance", "Also comedy"], similar.Select(s => s.Reason));
        Assert.All(similar, s => Assert.InRange(s.Score, 0.0001, 1));
    }

    [Fact]
    public async Task With_more_shows_sharing_a_genre_than_are_compared_the_providers_and_the_best_known_are()
    {
        var listed = Show("Seinfeld", ["Sitcom"]);
        var bestKnown = Show("Frasier", ["Comedy", "Romance"], popularity: 90);
        var friends = Show("Friends", ["Comedy", "Romance"], similar: listed.ShowId);
        await SaveAsync(friends, listed, bestKnown);
        // More than are compared with one show, each less like it than Frasier and less known.
        await SaveAsync([.. Enumerable.Range(0, 520).Select(i => Show($"Sketch {i}", ["Comedy", "Sketch"], popularity: 1))]);

        var similar = await SimilarAsync(friends, limit: 2);

        Assert.Equal([listed.ShowId, bestKnown.ShowId], similar.Select(s => s.ShowId));
    }

    [Fact]
    public async Task Only_as_many_as_asked_for_come_back_best_first()
    {
        var friends = Show("Friends", ["Comedy", "Romance"]);
        var closest = Show("Frasier", ["Comedy", "Romance"]);
        await SaveAsync(friends, closest, Show("Scrubs", ["Comedy", "Medical"]), Show("Cheers", ["Comedy", "Bar", "Boston"]));

        var similar = await SimilarAsync(friends, limit: 1);

        Assert.Equal(closest.ShowId, Assert.Single(similar).ShowId);
    }

    [Fact]
    public async Task A_shared_nanogenre_is_the_reason_before_any_other()
    {
        var friends = Show("Ted Lasso", ["Comedy"]);
        var other = Show("Brockmire", ["Comedy"]);
        await SaveAsync(friends, other,
            new ShowNanogenres { ShowId = friends.ShowId, Names = ["Sports comedy"] },
            new ShowNanogenres { ShowId = other.ShowId, Names = ["Sports comedy"] },
            new ShowDnaRow { ShowId = friends.ShowId, Traits = Dna((DnaTraits.Release, 1)) },
            new ShowDnaRow { ShowId = other.ShowId, Traits = Dna((DnaTraits.Release, 1)) });

        Assert.Equal("Also a sports comedy", Assert.Single(await SimilarAsync(friends)).Reason);
    }

    [Fact]
    public async Task Shows_made_alike_say_so_and_rank_above_ones_that_arent()
    {
        var target = Show("Stranger Things", ["Drama"]);
        var madeAlike = Show("Dark", ["Drama"]);
        var madeOtherwise = Show("ER", ["Drama"]);
        await SaveAsync(target, madeAlike, madeOtherwise,
            new ShowDnaRow { ShowId = target.ShowId, Traits = Dna((DnaTraits.Release, 1)) },
            new ShowDnaRow { ShowId = madeAlike.ShowId, Traits = Dna((DnaTraits.Release, 1)) },
            new ShowDnaRow { ShowId = madeOtherwise.ShowId, Traits = DnaTraits.All.ToDictionary(t => t.Key, t => 1 - t.Typical) });

        var similar = await SimilarAsync(target);

        Assert.Equal([madeAlike.ShowId, madeOtherwise.ShowId], similar.Select(s => s.ShowId));
        Assert.Equal(["Same DNA: drops all at once", "Also drama"], similar.Select(s => s.Reason));
        Assert.True(similar[0].Score > similar[1].Score);
    }
}
