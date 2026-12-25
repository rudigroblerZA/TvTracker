using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Providers.Memory;
using Social.Data;
using TvTracker;
using TvTracker.Tests;

[assembly: AssemblyFixture(typeof(PostgresServer))]

namespace Notifications.IntegrationTests;

/// <summary>
/// A test class with a Notifications database of its own for each test, migrated as the service migrates it.
/// </summary>
public abstract class NotificationsDatabaseTests(PostgresServer server) : IAsyncLifetime
{
    // A Wednesday evening, UTC.
    protected static readonly DateTimeOffset Now = new(2031, 5, 7, 20, 0, 0, TimeSpan.Zero);

    protected string ConnectionString { get; private set; } = "";

    protected FakeTimeProvider Time { get; } = new(Now);

    public async ValueTask InitializeAsync()
    {
        ConnectionString = await server.CreateDatabaseAsync();
        await using var db = Context();
        await db.Database.MigrateAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>A flag that is there to be asked about, on unless a test says otherwise.</summary>
    protected const string Flag = "season-verdicts";

    /// <summary>
    /// Flags answered from memory: <see cref="Flag"/> is on for everyone but those in <paramref name="offFor"/>.
    /// </summary>
    protected static async Task<CachedFlags> FlagsAsync(params string[] offFor)
    {
        var provider = new InMemoryProvider(new Dictionary<string, Flag>
        {
            [Flag] = new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, "on",
                context => offFor.Contains(context.TargetingKey) ? "off" : "on"),
            [FeatureFlags.CrossoverAlerts] = new Flag<bool>(new Dictionary<string, bool> { ["on"] = true }, "on")
        });
        var domain = Guid.NewGuid().ToString();
        await Api.Instance.SetProviderAsync(domain, provider);
        return new CachedFlags(Api.Instance.GetClient(domain), new MemoryCache(new MemoryCacheOptions()));
    }

    protected SocialContext Context() => new(new DbContextOptionsBuilder<SocialContext>().UseNpgsql(ConnectionString).Options);

    protected async Task SaveAsync(params object[] rows)
    {
        await using var db = Context();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }
}
