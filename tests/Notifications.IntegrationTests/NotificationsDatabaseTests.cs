using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Notifications.Data;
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

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    protected NotificationsContext Context() => new(new DbContextOptionsBuilder<NotificationsContext>().UseNpgsql(ConnectionString).Options);

    protected async Task SaveAsync(params object[] rows)
    {
        await using var db = Context();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }
}
