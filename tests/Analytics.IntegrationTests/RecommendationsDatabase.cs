using Microsoft.EntityFrameworkCore;
using Analytics.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Analytics.IntegrationTests;

/// <summary>
/// A test class of recommendations with an Analytics database of its own for each test, migrated as the service
/// migrates it: a member's picks are made from every show there is, so tests can't share one and keep apart.
/// </summary>
public abstract class RecommendationsDatabaseTests(PostgresServer server) : IAsyncLifetime
{
    private string connectionString = "";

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

    protected AnalyticsContext Context() => new(new DbContextOptionsBuilder<AnalyticsContext>().UseNpgsql(connectionString).Options);

    /// <summary>
    /// The stored lists, over <paramref name="db"/>, by the clock given.
    /// </summary>
    protected static RecommendationStore Store(AnalyticsContext db, TimeProvider time) => new(db, new Recommender(db), time);

    protected static readonly string[] Scripted = ["scripted", "english"];

    protected static ShowCopy Show(string title, string[] genres, string[]? keywords = null, double popularity = 0, params Guid[] similar) => new()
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

    protected static UserFollow Follows(string userId, ShowCopy show) => new() { UserId = userId, ShowId = show.ShowId };

    protected static IEnumerable<UserEpisodeWatch> Watched(string userId, ShowCopy show, int episodes) =>
        Enumerable.Range(0, episodes).Select(_ => new UserEpisodeWatch { UserId = userId, EpisodeId = Guid.NewGuid(), ShowId = show.ShowId });

    protected static UserShowRating Rated(string userId, ShowCopy show, int stars) => new() { UserId = userId, ShowId = show.ShowId, Stars = stars };

    protected async Task SaveAsync(params object[] rows)
    {
        await using var db = Context();
        // A row, or several of them (a member's watched episodes).
        db.AddRange(rows.SelectMany(r => r is System.Collections.IEnumerable many ? many.Cast<object>() : [r]));
        await db.SaveChangesAsync(Ct);
    }
}
