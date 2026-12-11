using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// Members' rows coming out of Tracking's and Ratings' old databases into the catalog's (<see cref="MergedDatabases"/>),
/// on a real server: the old databases are made under their own names, with the tables as those services left them
/// (the same shapes the catalog now has), and the catalog's is a new one beside them.
/// </summary>
public sealed class MergedDatabasesTests(PostgresServer server) : IAsyncLifetime
{
    private static readonly DateTime Then = new(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc);
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));
    private string catalog = "";

    private readonly Guid show = Guid.NewGuid(), watched = Guid.NewGuid(), unwatched = Guid.NewGuid(), person = Guid.NewGuid();

    public async ValueTask InitializeAsync() => catalog = await server.CreateDatabaseAsync();

    /// <summary>
    /// The old databases go, so nothing else on the server finds them.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var name in MergedDatabases.Names)
        {
            await OnServerAsync($"drop database if exists {name} with (force)");
        }
    }

    private string Named(string database) => new NpgsqlConnectionStringBuilder(catalog) { Database = database }.ConnectionString;

    private async Task OnServerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Named("postgres"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // Retrying, as Aspire's AddNpgsqlDbContext makes Catalog.API's: such a strategy refuses a transaction begun outside it.
    private static CatalogContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<CatalogContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseVector().EnableRetryOnFailure()).Options);

    private async Task<CatalogContext> OldAsync(string database)
    {
        await OnServerAsync($"create database {database}");
        var db = Context(Named(database));
        await db.Database.MigrateAsync(Ct);
        return db;
    }

    private async Task MoveAsync()
    {
        await using var db = Context(catalog);
        await MergedDatabases.MoveAsync(db, catalog, time, NullLogger.Instance, Ct);
    }

    private static IntegrationEventLogEntry Event(EventState state) => new()
    {
        EventId = Guid.NewGuid(),
        EventTypeName = typeof(ShowFollowedIntegrationEvent).AssemblyQualifiedName!,
        Content = "{}",
        CreatedAtUtc = Then,
        State = state
    };

    [Fact]
    public async Task Members_rows_come_across_once_and_what_was_only_a_copy_does_not()
    {
        await using (var db = Context(catalog))
        {
            await db.Database.MigrateAsync(Ct);
        }
        // Neither old database is there yet: nothing to do, and nothing marked as done.
        await MoveAsync();
        await using (var db = Context(catalog))
        {
            Assert.Empty(await db.MovedDatabases.ToListAsync(Ct));
        }

        var (unsentFollow, unsentRating) = (Event(EventState.NotPublished), Event(EventState.PublishFailed));
        await using (var tracking = await OldAsync("trackingdb"))
        {
            tracking.Follows.Add(new Follow { UserId = "ann", ShowId = show, Status = WatchStatus.Paused, FollowedAtUtc = Then, UpdatedAtUtc = Then });
            tracking.WatchedEpisodes.Add(new WatchedEpisode { UserId = "ann", EpisodeId = watched, ShowId = show, WatchedAtUtc = Then });
            tracking.Lists.Add(new UserList
            {
                Id = Guid.NewGuid(),
                UserId = "ann",
                Name = "Comfort",
                CreatedAtUtc = Then,
                UpdatedAtUtc = Then,
                Shared = true,
                LinkToken = "token",
                Items = [new UserListItem { ShowId = show, Position = 0, AddedAtUtc = Then }]
            });
            tracking.Plans.Add(new UserPlanCopy { UserId = "ann", Plan = Plans.Plus, ChangedAtUtc = Then });
            tracking.IntegrationEventLogs.AddRange(unsentFollow, Event(EventState.Published));
            await tracking.SaveChangesAsync(Ct);
            await tracking.MarkErasedAsync("gone-from-tracking", Ct);
        }
        await using (var ratings = await OldAsync("ratingsdb"))
        {
            // Ratings' own copy of what was watched, which its votes hung on: one watch Tracking has, one it doesn't.
            ratings.WatchedEpisodes.AddRange(
                new WatchedEpisode { UserId = "ann", EpisodeId = watched, ShowId = show, WatchedAtUtc = Then },
                new WatchedEpisode { UserId = "ann", EpisodeId = unwatched, ShowId = show, WatchedAtUtc = Then });
            ratings.CharacterVotes.AddRange(
                new CharacterVote { UserId = "ann", EpisodeId = watched, ShowId = show, PersonId = person, CreatedAtUtc = Then },
                new CharacterVote { UserId = "ann", EpisodeId = unwatched, ShowId = show, PersonId = person, CreatedAtUtc = Then });
            ratings.ShowRatings.Add(new ShowRating { UserId = "ann", ShowId = show, Stars = 4, RatedAtUtc = Then });
            ratings.EpisodeRatings.Add(new EpisodeRating { UserId = "ann", EpisodeId = watched, ShowId = show, Stars = 5, RatedAtUtc = Then });
            ratings.Comments.Add(new Comment { Id = Guid.NewGuid(), EpisodeId = watched, ShowId = show, UserId = "ann", DisplayName = "Ann", Text = "That ending!", CreatedAtUtc = Then });
            ratings.Reactions.Add(new Reaction { UserId = "ann", EpisodeId = watched, Emoji = "🔥", CreatedAtUtc = Then });
            ratings.Duels.Add(new EpisodeDuel { Id = Guid.NewGuid(), UserId = "ann", ShowId = show, WinnerId = watched, LoserId = unwatched, DecidedAtUtc = Then });
            ratings.IntegrationEventLogs.Add(unsentRating);
            await ratings.SaveChangesAsync(Ct);
            await ratings.MarkErasedAsync("gone-from-ratings", Ct);
        }

        await MoveAsync();

        await using (var db = Context(catalog))
        {
            var follow = await db.Follows.SingleAsync(Ct);
            Assert.Equal(("ann", show, WatchStatus.Paused, Then), (follow.UserId, follow.ShowId, follow.Status, follow.FollowedAtUtc));
            // Tracking's watch, not Ratings' copy of one Tracking no longer has; and the vote that hung on that copy goes with it.
            Assert.Equal(watched, (await db.WatchedEpisodes.SingleAsync(Ct)).EpisodeId);
            Assert.Equal(watched, (await db.CharacterVotes.SingleAsync(Ct)).EpisodeId);
            var list = await db.Lists.Include(l => l.Items).SingleAsync(Ct);
            Assert.Equal(("Comfort", true, "token", show), (list.Name, list.Shared, list.LinkToken, list.Items.Single().ShowId));
            Assert.Equal(Plans.Plus, (await db.Plans.SingleAsync(Ct)).Plan);
            Assert.Equal(4, (await db.ShowRatings.SingleAsync(Ct)).Stars);
            Assert.Equal(5, (await db.EpisodeRatings.SingleAsync(Ct)).Stars);
            Assert.Equal("That ending!", (await db.Comments.SingleAsync(Ct)).Text);
            Assert.Equal("🔥", (await db.Reactions.SingleAsync(Ct)).Emoji);
            Assert.Single(await db.Duels.ToListAsync(Ct));
            // Who was erased stays on record, so a late event about them is still skipped.
            Assert.True(await db.IsErasedAsync("gone-from-tracking", Ct));
            Assert.True(await db.IsErasedAsync("gone-from-ratings", Ct));
            // Events the old services hadn't sent are the catalog's to send; ones already sent stay behind.
            Assert.Equivalent(new[] { unsentFollow.EventId, unsentRating.EventId }, await db.IntegrationEventLogs.Select(e => e.EventId).ToListAsync(Ct));
            var moved = await db.MovedDatabases.OrderBy(m => m.Name).ToListAsync(Ct);
            Assert.Equal([("ratingsdb", time.GetUtcNow().UtcDateTime), ("trackingdb", time.GetUtcNow().UtcDateTime)], moved.Select(m => (m.Name, m.MovedAtUtc)));
            Assert.Equal(7, moved[1].Rows);

            // She unfollows; the next start doesn't bring the follow back from the old database, which is still there.
            await db.Follows.ExecuteDeleteAsync(Ct);
        }
        await MoveAsync();
        await using (var db = Context(catalog))
        {
            Assert.Empty(await db.Follows.ToListAsync(Ct));
            Assert.Single(await db.WatchedEpisodes.ToListAsync(Ct));
        }
    }
}
