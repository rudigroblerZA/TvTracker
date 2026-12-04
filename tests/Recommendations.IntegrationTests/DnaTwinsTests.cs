using Recommendations.API.Services;
using Recommendations.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Recommendations.IntegrationTests;

/// <summary>
/// DNA twins: made like the show, about something else.
/// </summary>
public sealed class DnaTwinsTests(PostgresServer server) : RecommendationsDatabaseTests(server)
{
    // Two traits that set a show apart: it drops all at once, in long seasons.
    private static Dictionary<string, double> Binge() => Dna((DnaTraits.Release, 1), (DnaTraits.SeasonSize, 1));

    private static ShowDna Made(ShowFeatures show, Dictionary<string, double> traits) => new() { ShowId = show.ShowId, Traits = traits };

    private async Task<List<DnaTwin>> TwinsAsync(ShowFeatures show, int limit = 10)
    {
        await using var db = Context();
        return await new RecommendationEngine(db).GetDnaTwinsAsync(show.ShowId, limit, Ct);
    }

    [Fact]
    public async Task A_twin_is_made_alike_and_about_something_else()
    {
        var target = Show("Stranger Things", ["Drama", "Science-Fiction"]);
        var twin = Show("The Crown", ["Drama", "History", "Biography"]);
        await SaveAsync(target, twin, Made(target, Binge()), Made(twin, Binge()));

        var found = Assert.Single(await TwinsAsync(target));

        Assert.Equal((twin.ShowId, 1), (found.ShowId, found.Similarity));
        Assert.Equal(["Drops all at once", "Long seasons"], found.SharedTraits);
        Assert.Equal(["History", "Biography"], found.OtherGenres);
    }

    [Fact]
    public async Task A_show_without_DNA_has_no_twins()
    {
        var target = Show("Stranger Things", ["Drama"]);
        var other = Show("The Crown", ["History"]);
        await SaveAsync(target, other, Made(other, Binge()));

        Assert.Empty(await TwinsAsync(target));
    }

    [Fact]
    public async Task Shows_about_the_same_thing_or_of_another_kind_or_made_otherwise_are_not_twins()
    {
        var target = Show("Stranger Things", ["Drama", "Science-Fiction"]);
        var sameGenres = Show("Dark", ["Drama", "Science-Fiction"]);
        var nothingOfItsOwn = Show("Plain Drama", ["Drama"]);
        var anotherKind = Show("Love Is Blind", ["Romance"], ["reality", "english"]);
        var onTheOthersList = Show("The OA", ["Mystery"], similar: target.ShowId);
        var sameNanogenre = Show("Wednesday", ["Comedy"]);
        var oneSharedTrait = Show("Bridgerton", ["Romance"]);
        var madeOtherwise = Show("ER", ["Medical"]);
        var withoutDna = Show("Columbo", ["Crime"]);
        await SaveAsync(target, sameGenres, nothingOfItsOwn, anotherKind, onTheOthersList, sameNanogenre, oneSharedTrait, madeOtherwise, withoutDna,
            Made(target, Binge()), Made(sameGenres, Binge()), Made(nothingOfItsOwn, Binge()), Made(anotherKind, Binge()),
            Made(onTheOthersList, Binge()), Made(sameNanogenre, Binge()),
            Made(oneSharedTrait, Dna((DnaTraits.Release, 1))),
            Made(madeOtherwise, DnaTraits.All.ToDictionary(t => t.Key, t => 1 - t.Typical)),
            new ShowNanogenres { ShowId = target.ShowId, Names = ["Small-town supernatural"] },
            new ShowNanogenres { ShowId = sameNanogenre.ShowId, Names = ["Small-town supernatural"] });

        Assert.Empty(await TwinsAsync(target));
    }

    [Fact]
    public async Task The_closest_twins_come_first_then_the_more_popular()
    {
        var target = Show("Stranger Things", ["Drama"]);
        var close = Show("The Crown", ["History"], popularity: 10);
        var closeAndPopular = Show("Bridgerton", ["Romance"], popularity: 90);
        var lessClose = Show("Narcos", ["Crime"], popularity: 99);
        await SaveAsync(target, close, closeAndPopular, lessClose,
            Made(target, Binge()), Made(close, Binge()), Made(closeAndPopular, Binge()),
            Made(lessClose, Dna((DnaTraits.Release, 1), (DnaTraits.SeasonSize, 1), (DnaTraits.Acclaim, 0.9))));

        var twins = await TwinsAsync(target, limit: 3);

        Assert.Equal([closeAndPopular.ShowId, close.ShowId, lessClose.ShowId], twins.Select(t => t.ShowId));
        Assert.Single(await TwinsAsync(target, limit: 1));
    }
}
