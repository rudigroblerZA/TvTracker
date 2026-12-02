using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Tracking.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Tracking.IntegrationTests;

/// <summary>
/// The outbox every service publishes through (<see cref="IntegrationEventOutbox{TContext}"/>), against Postgres with
/// Tracking's database standing in for any service's: an event is stored with the change that raised it, sent after
/// the save, and owed until the bus has taken it.
/// </summary>
public sealed class OutboxTests(TrackingDatabase database) : IClassFixture<TrackingDatabase>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly Bus bus = new();

    /// <summary>
    /// The outbox reads every row there is, so each test starts with none.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        await using var db = database.Context();
        await db.IntegrationEventLogs.ExecuteDeleteAsync(Ct);
        await db.ProcessedIntegrationEvents.ExecuteDeleteAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// A bus that takes what it is given, except the members named in <see cref="Refuses"/>.
    /// </summary>
    private sealed class Bus : IEventBus
    {
        public List<string> Sent { get; } = [];

        public HashSet<string> Refuses { get; } = [];

        public Task PublishAsync(IntegrationEvent e, CancellationToken cancellationToken = default)
        {
            var member = ((UserDeletedIntegrationEvent)e).UserId;
            if (Refuses.Contains(member))
            {
                throw new InvalidOperationException("The broker is away.");
            }
            Sent.Add(member);
            return Task.CompletedTask;
        }
    }

    private IntegrationEventOutbox<TrackingContext> Outbox(TrackingContext db) =>
        new(db, bus, time, NullLogger<IntegrationEventOutbox<TrackingContext>>.Instance);

    /// <summary>
    /// Stores an event for each member, a minute apart, without sending any.
    /// </summary>
    private async Task StoreAsync(params string[] members)
    {
        await using var db = database.Context();
        var outbox = Outbox(db);
        foreach (var member in members)
        {
            outbox.Add(new UserDeletedIntegrationEvent(member));
            await db.SaveChangesAsync(Ct);
            time.Advance(TimeSpan.FromMinutes(1));
        }
    }

    private async Task<List<(string Member, EventState State, int TimesSent)>> RowsAsync()
    {
        await using var db = database.Context();
        var rows = await db.IntegrationEventLogs.AsNoTracking().OrderBy(e => e.CreatedAtUtc).ToListAsync(Ct);
        return [.. rows.Select(e => (System.Text.Json.JsonDocument.Parse(e.Content).RootElement.GetProperty("userId").GetString()!, e.State, e.TimesSent))];
    }

    [Fact]
    public async Task An_added_event_is_stored_by_the_save_and_sent_after_it_in_the_order_added()
    {
        await using var db = database.Context();
        var outbox = Outbox(db);
        outbox.Add(new UserDeletedIntegrationEvent("first"));
        outbox.Add(new UserDeletedIntegrationEvent("second"));
        outbox.Add(new UserDeletedIntegrationEvent("third"));

        // Not before the save: an event for a change that was never made is never sent.
        Assert.Empty(await RowsAsync());
        Assert.Empty(bus.Sent);

        await db.SaveChangesAsync(Ct);
        Assert.Equal([EventState.NotPublished, EventState.NotPublished, EventState.NotPublished], (await RowsAsync()).Select(r => r.State));

        await outbox.PublishAddedAsync(Ct);

        // All three were stored at the same moment, so the order is the outbox's own.
        Assert.Equal(["first", "second", "third"], bus.Sent);
        Assert.All(await RowsAsync(), row => Assert.Equal((EventState.Published, 1), (row.State, row.TimesSent)));

        // Asked again, it has nothing left to send.
        await outbox.PublishAddedAsync(Ct);
        Assert.Equal(3, bus.Sent.Count);
    }

    [Fact]
    public async Task An_event_the_save_never_stored_is_not_sent()
    {
        await using var db = database.Context();
        var outbox = Outbox(db);
        outbox.Add(new UserDeletedIntegrationEvent("never"));
        db.ChangeTracker.Clear();

        await outbox.PublishAddedAsync(Ct);

        Assert.Empty(bus.Sent);
    }

    [Fact]
    public async Task An_event_the_bus_refuses_is_marked_failed_without_holding_up_the_rest_and_is_sent_by_a_later_pass()
    {
        bus.Refuses.Add("second");
        await using (var db = database.Context())
        {
            var outbox = Outbox(db);
            outbox.Add(new UserDeletedIntegrationEvent("first"));
            await db.SaveChangesAsync(Ct);
            time.Advance(TimeSpan.FromSeconds(1));
            outbox.Add(new UserDeletedIntegrationEvent("second"));
            await db.SaveChangesAsync(Ct);
            time.Advance(TimeSpan.FromSeconds(1));
            outbox.Add(new UserDeletedIntegrationEvent("third"));
            await db.SaveChangesAsync(Ct);

            await outbox.PublishAddedAsync(Ct);
        }

        Assert.Equal(["first", "third"], bus.Sent);
        Assert.Equal([("first", EventState.Published, 1), ("second", EventState.PublishFailed, 1), ("third", EventState.Published, 1)], await RowsAsync());

        // The broker is back; the background publisher's pass sends what is owed, and only that.
        bus.Refuses.Clear();
        time.Advance(TimeSpan.FromMinutes(1));
        await using (var db = database.Context())
        {
            await Outbox(db).PublishPendingAsync(TimeSpan.FromSeconds(30), Ct);
        }

        Assert.Equal(["first", "third", "second"], bus.Sent);
        Assert.Equal([("first", EventState.Published, 1), ("second", EventState.Published, 2), ("third", EventState.Published, 1)], await RowsAsync());
    }

    [Fact]
    public async Task The_background_pass_sends_what_is_old_enough_oldest_first_and_leaves_the_rest_to_the_request_that_stored_it()
    {
        // Stored 3, 2 and 1 minutes ago.
        await StoreAsync("oldest", "older", "new");

        await using var db = database.Context();
        await Outbox(db).PublishPendingAsync(TimeSpan.FromSeconds(90), Ct);

        Assert.Equal(["oldest", "older"], bus.Sent);
        Assert.Equal([("oldest", EventState.Published, 1), ("older", EventState.Published, 1), ("new", EventState.NotPublished, 0)], await RowsAsync());

        // A second pass doesn't send them again.
        await Outbox(db).PublishPendingAsync(TimeSpan.FromSeconds(90), Ct);
        Assert.Equal(2, bus.Sent.Count);
    }

    [Fact]
    public async Task Trimming_drops_published_events_and_inbox_marks_that_are_old_enough_and_keeps_what_is_still_owed()
    {
        bus.Refuses.Add("refused");
        // Stored 4, 3, 2 and 1 minutes ago.
        await StoreAsync("sent long ago", "refused", "never sent", "sent lately");
        await using var db = database.Context();
        var outbox = Outbox(db);
        var owed = await db.IntegrationEventLogs.SingleAsync(e => e.Content.Contains("never sent"), Ct);
        await outbox.PublishPendingAsync(TimeSpan.Zero, Ct);
        owed.State = EventState.NotPublished;
        var now = time.GetUtcNow().UtcDateTime;
        db.ProcessedIntegrationEvents.AddRange(
            new ProcessedIntegrationEvent { EventId = Guid.NewGuid(), Handler = "old", ProcessedAtUtc = now.AddDays(-10) },
            new ProcessedIntegrationEvent { EventId = Guid.NewGuid(), Handler = "recent", ProcessedAtUtc = now.AddDays(-1) });
        await db.SaveChangesAsync(Ct);

        // Published before 90 seconds ago, processed before a week ago.
        var trimmed = await outbox.TrimAsync(now.AddSeconds(-90), now.AddDays(-7), batch: 100, Ct);

        Assert.Equal((1, 1), trimmed);
        // The failed and the unsent are older than the cutoff too, and are kept: the publisher still owes them.
        Assert.Equal(["refused", "never sent", "sent lately"], (await RowsAsync()).Select(r => r.Member));
        Assert.Equal(["recent"], await db.ProcessedIntegrationEvents.AsNoTracking().Select(p => p.Handler).ToListAsync(Ct));
    }

    [Fact]
    public async Task Trimming_takes_no_more_than_the_batch_at_a_time_oldest_first()
    {
        await StoreAsync("first", "second", "third");
        await using var db = database.Context();
        var outbox = Outbox(db);
        await outbox.PublishPendingAsync(TimeSpan.Zero, Ct);
        var now = time.GetUtcNow().UtcDateTime;

        var trimmed = await outbox.TrimAsync(now, now, batch: 2, Ct);

        Assert.Equal((2, 0), trimmed);
        Assert.Equal(["third"], (await RowsAsync()).Select(r => r.Member));
    }
}
