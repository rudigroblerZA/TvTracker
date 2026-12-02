using Microsoft.EntityFrameworkCore;
using Recommendations.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

[assembly: AssemblyFixture(typeof(PostgresServer))]

namespace Recommendations.IntegrationTests;

/// <summary>
/// A test class with a Recommendations database of its own for each test, migrated as the service migrates it: the
/// engine reads every show there is, so tests can't share one and keep apart.
/// </summary>
public abstract class RecommendationsDatabaseTests(PostgresServer server) : IAsyncLifetime
{
    private string connectionString = "";

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        connectionString = await server.CreateDatabaseAsync();
        await using var db = Context();
        await db.Database.MigrateAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    protected RecommendationsContext Context() => new(new DbContextOptionsBuilder<RecommendationsContext>().UseNpgsql(connectionString).Options);

    protected static readonly string[] Scripted = ["scripted", "english"];

    protected static ShowFeatures Show(string title, string[] genres, string[]? keywords = null, double popularity = 0, params Guid[] similar) => new()
    {
        ShowId = Guid.NewGuid(),
        Title = title,
        Genres = [.. genres],
        Keywords = [.. keywords ?? Scripted],
        SimilarShowIds = [.. similar],
        Popularity = popularity
    };

    /// <summary>
    /// Every trait at the typical show's value, so none is distinctive, except those given.
    /// </summary>
    protected static Dictionary<string, double> Dna(params (string Key, double Value)[] overrides)
    {
        var dna = DnaTraits.All.ToDictionary(t => t.Key, t => t.Typical);
        foreach (var (key, value) in overrides)
        {
            dna[key] = value;
        }
        return dna;
    }

    protected static UserShowSignal Follows(string userId, ShowFeatures show) => new() { UserId = userId, ShowId = show.ShowId, Followed = true };

    protected async Task SaveAsync(params object[] rows)
    {
        await using var db = Context();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }
}
