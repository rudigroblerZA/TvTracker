using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Social.Data;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// Members' rows coming out of Notifications' old database into Social's (<see cref="MergedDatabases"/>), on a real
/// server: the old database is made under its own name from the script of that service's migrations
/// (<c>notificationsdb.sql</c>, as its last one left it), and Social's is a new one beside it.
/// </summary>
public sealed class MergedDatabasesTests(PostgresServer server) : IAsyncLifetime
{
    private static readonly DateTime Then = new(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc);
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
    private string social = "";

    private readonly Guid show = Guid.NewGuid(), item = Guid.NewGuid(), unsent = Guid.NewGuid(), crossover = Guid.NewGuid();

    public async ValueTask InitializeAsync() => social = await server.CreateDatabaseAsync();

    /// <summary>
    /// The old database goes, so nothing else on the server finds it.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var name in MergedDatabases.Names)
        {
            await ExecuteAsync("postgres", $"drop database if exists {name} with (force)");
        }
    }

    private async Task ExecuteAsync(string database, string sql, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(social) { Database = database, Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        // By name: a command of several statements can't take them by position.
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync(Ct);
    }

    // Retrying, as Aspire's AddNpgsqlDbContext makes Social.API's: such a strategy refuses a transaction begun outside it.
    private SocialContext Context() =>
        new(new DbContextOptionsBuilder<SocialContext>().UseNpgsql(social, npgsql => npgsql.EnableRetryOnFailure()).Options);

    private async Task MoveAsync()
    {
        await using var db = Context();
        await MergedDatabases.MoveAsync(db, social, time, NullLogger.Instance, Ct);
    }

    private async Task OldDatabaseAsync(string name)
    {
        await ExecuteAsync("postgres", $"create database {name}");
        await using var script = typeof(MergedDatabasesTests).Assembly.GetManifestResourceStream("notificationsdb.sql")!;
        using var reader = new StreamReader(script);
        await ExecuteAsync(name, await reader.ReadToEndAsync(Ct));
    }

    [Fact]
    public async Task A_table_that_takes_longer_than_a_command_may_still_comes_across()
    {
        await using (var db = Context())
        {
            await db.Database.MigrateAsync(Ct);
        }
        await OldDatabaseAsync("notificationsdb");
        await ExecuteAsync("notificationsdb", """
            insert into devices ("Id", "UserId", "Platform", "Token", "CreatedAtUtc", "LastSeenAtUtc") values (gen_random_uuid(), 'ann', 0, 'fcm-token', @then, @then)
            """, ("then", Then));
        // Stands in for millions of rows: writing them takes three seconds, where a command may take one.
        await ExecuteAsync(new NpgsqlConnectionStringBuilder(social).Database!, """
            create function slow() returns trigger language plpgsql as 'begin perform pg_sleep(3); return new; end';
            create trigger slow before insert on notification_devices for each row execute function slow();
            """);
        social = new NpgsqlConnectionStringBuilder(social) { CommandTimeout = 1 }.ConnectionString;

        await MoveAsync();

        await using (var db = Context())
        {
            Assert.Equal("fcm-token", (await db.Devices.SingleAsync(Ct)).Token);
        }
    }

    [Fact]
    public async Task Members_rows_come_across_once_and_the_copy_of_who_follows_what_does_not()
    {
        await using (var db = Context())
        {
            await db.Database.MigrateAsync(Ct);
        }
        // The old database isn't there yet: nothing to do, and nothing marked as done.
        await MoveAsync();
        await using (var db = Context())
        {
            Assert.Empty(await db.MovedDatabases.ToListAsync(Ct));
        }

        const string Old = "notificationsdb";
        await OldDatabaseAsync(Old);
        await ExecuteAsync(Old, """
            insert into preferences ("UserId", "NewEpisodes", "NewSeasons", "StatusChanges", "SeasonVerdicts", "PushEnabled", "WebPushEnabled", "EmailEnabled",
                "Email", "QuietHoursStart", "QuietHoursEnd", "TimeZone", "WeeklyDigest", "DigestDay", "DigestHour", "UpdatedAtUtc", "ProfileAsOfUtc")
            values ('ann', true, false, true, true, true, false, true, 'ann@example.test', '22:00', '07:00', 'Africa/Johannesburg', true, 6, 8, @then, @then);
            insert into show_preferences ("UserId", "ShowId", "Muted") values ('ann', @show, true);
            insert into devices ("Id", "UserId", "Platform", "Token", "CreatedAtUtc", "LastSeenAtUtc") values (gen_random_uuid(), 'ann', 0, 'fcm-token', @then, @then);
            insert into followers ("UserId", "ShowId", "FollowedAtUtc") values ('ann', @show, @then);
            insert into inbox ("Id", "UserId", "Kind", "Title", "Body", "Link", "ShowId", "SourceEventId", "CreatedAtUtc")
            values (@item, 'ann', 0, 'Harbor', 'S01E02 is out now.', '/shows/1', @show, gen_random_uuid(), @then);
            insert into deliveries ("Id", "InboxItemId", "UserId", "Channel", "Status", "ScheduledForUtc", "Attempts") values (gen_random_uuid(), @item, 'ann', 2, 0, @then, 0);
            insert into preferences ("UserId", "NewEpisodes", "NewSeasons", "StatusChanges", "SeasonVerdicts", "PushEnabled", "WebPushEnabled", "EmailEnabled",
                "Email", "TimeZone", "WeeklyDigest", "DigestDay", "DigestHour", "UpdatedAtUtc")
            values ('bob', true, true, true, true, true, false, true, 'bob@example.test', 'UTC', false, 0, 8, @then);
            insert into devices ("Id", "UserId", "Platform", "Token", "CreatedAtUtc", "LastSeenAtUtc") values (gen_random_uuid(), 'bob', 0, 'bobs-token', @then, @then);
            insert into inbox ("Id", "UserId", "Kind", "Title", "Body", "ShowId", "SourceEventId", "CreatedAtUtc")
            values (gen_random_uuid(), 'bob', 0, 'Harbor', 'S01E02 is out now.', @show, gen_random_uuid(), @then);
            insert into integration_event_log ("EventId", "EventTypeName", "Content", "CreatedAtUtc", "State", "TimesSent")
            values (@unsent, 'An.Event', '{}', @then, 0, 0), (gen_random_uuid(), 'An.Event', '{}', @then, 1, 1);
            insert into processed_integration_events ("EventId", "Handler", "ProcessedAtUtc")
            values (@crossover, 'CrossoverNotificationHandler', @then), (gen_random_uuid(), 'UserEventHandlers.ShowFollowedIntegrationEvent', @then);
            """, ("then", Then), ("show", show), ("item", item), ("unsent", unsent), ("crossover", crossover));
        await using (var old = new SocialContext(new DbContextOptionsBuilder<SocialContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(social) { Database = Old, Pooling = false }.ConnectionString).Options))
        {
            // The table is the same in every service: who was erased there is recorded as that service recorded it.
            await old.MarkErasedAsync("gone-from-notifications", Ct);
        }

        // Bob deleted his account just before the move: Social had dealt with it, Notifications was stopped first.
        await using (var db = Context())
        {
            await db.MarkErasedAsync("bob", Ct);
        }

        await MoveAsync();

        await using (var db = Context())
        {
            // Nothing of Bob's is here: every table below holds Ann's row alone.
            Assert.Equal(["ann"], await NotificationRows.MembersAsync(db, Ct));
            var prefs = await db.NotificationPreferences.SingleAsync(Ct);
            Assert.Equal(("ann", false, "ann@example.test", new TimeOnly(22, 0), "Africa/Johannesburg", true, DayOfWeek.Saturday, 8, Then),
                (prefs.UserId, prefs.NewSeasons, prefs.Email, prefs.QuietHoursStart, prefs.TimeZone, prefs.WeeklyDigest, prefs.DigestDay, prefs.DigestHour, prefs.ProfileAsOfUtc));
            var muted = await db.ShowPreferences.SingleAsync(Ct);
            Assert.Equal((show, true), (muted.ShowId, muted.Muted));
            var device = await db.Devices.SingleAsync(Ct);
            Assert.Equal((DevicePlatform.Android, "fcm-token"), (device.Platform, device.Token));
            var delivery = await db.Deliveries.Include(d => d.InboxItem).SingleAsync(Ct);
            Assert.Equal((item, "Harbor", DeliveryChannel.Email, DeliveryStatus.Pending),
                (delivery.InboxItem.Id, delivery.InboxItem.Title, delivery.Channel, delivery.Status));
            // Who follows what is Social's own copy: Notifications' isn't brought across to stand beside it.
            Assert.Empty(await db.UserShows.ToListAsync(Ct));
            // Who was erased stays on record, so a late event about them is still skipped.
            Assert.True(await db.IsErasedAsync("gone-from-notifications", Ct));
            // An event the old service hadn't sent is Social's to send; one already sent stays behind.
            Assert.Equal([unsent], await db.IntegrationEventLogs.Select(e => e.EventId).ToListAsync(Ct));
            // A crossover already told isn't told again when it is next sent; the old copy's handlers have no say here.
            var dealtWith = await db.ProcessedIntegrationEvents.SingleAsync(Ct);
            Assert.Equal((crossover, "CrossoverNotificationHandler"), (dealtWith.EventId, dealtWith.Handler));
            var moved = await db.MovedDatabases.SingleAsync(Ct);
            Assert.Equal(("notificationsdb", time.GetUtcNow().UtcDateTime, 11L), (moved.Name, moved.MovedAtUtc, moved.Rows));

            // She takes her phone off; the next start doesn't bring it back from the old database, which is still there.
            await db.Devices.ExecuteDeleteAsync(Ct);
        }
        await MoveAsync();
        await using (var db = Context())
        {
            Assert.Empty(await db.Devices.ToListAsync(Ct));
            Assert.Single(await db.Inbox.ToListAsync(Ct));
        }
    }
}
