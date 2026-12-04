using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Tracking.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Tracking.IntegrationTests;

/// <summary>
/// The inbox every service's handlers go through (<see cref="InboxExtensions.HandleOnceAsync"/>), against Postgres with
/// Tracking's database standing in for any service's: an event is applied once per handler, and its change and its
/// mark are saved together or not at all.
/// </summary>
public sealed class HandledOnceTests(TrackingDatabase database) : IClassFixture<TrackingDatabase>
{
    private const string Handler = "A handler";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string userId = $"user-{Guid.NewGuid():N}";

    private Task<List<string>> PlansAsync(TrackingContext db) =>
        db.Plans.AsNoTracking().Where(p => p.UserId.StartsWith(userId)).OrderBy(p => p.UserId).Select(p => p.UserId).ToListAsync(Ct);

    private UserPlanCopy Plan(string suffix = "") => new() { UserId = userId + suffix, Plan = Plans.Plus, ChangedAtUtc = DateTimeOffset.UtcNow };

    [Fact]
    public async Task An_event_delivered_again_is_applied_once()
    {
        var e = new UserDeletedIntegrationEvent(userId);
        var applied = 0;
        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var db = database.Context();
            await db.HandleOnceAsync(e, Handler, () =>
            {
                applied++;
                db.Plans.Add(Plan($"-{applied}"));
                return Task.CompletedTask;
            }, Ct);
        }

        await using var read = database.Context();
        Assert.Equal(1, applied);
        Assert.Equal([$"{userId}-1"], await PlansAsync(read));
    }

    [Fact]
    public async Task The_mark_carries_the_time_on_the_services_clock()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2031, 5, 6, 7, 8, 9, TimeSpan.Zero));
        await using var services = new ServiceCollection().AddSingleton<TimeProvider>(time).BuildServiceProvider();
        var e = new UserDeletedIntegrationEvent(userId);
        await using (var db = database.Context(services))
        {
            await db.HandleOnceAsync(e, Handler, () => Task.CompletedTask, Ct);
        }

        await using var read = database.Context();
        var mark = await read.ProcessedIntegrationEvents.SingleAsync(p => p.EventId == e.Id, Ct);
        Assert.Equal(time.GetUtcNow().UtcDateTime, mark.ProcessedAtUtc);
    }

    [Fact]
    public async Task Another_handler_of_the_same_event_still_applies_it()
    {
        var e = new UserDeletedIntegrationEvent(userId);
        var applied = new List<string>();
        foreach (var handler in new[] { Handler, "Another handler" })
        {
            await using var db = database.Context();
            await db.HandleOnceAsync(e, handler, () =>
            {
                applied.Add(handler);
                return Task.CompletedTask;
            }, Ct);
        }

        Assert.Equal([Handler, "Another handler"], applied);
    }

    [Fact]
    public async Task An_event_about_a_member_whose_deletion_is_on_record_is_skipped()
    {
        var other = userId + "-other";
        await using (var db = database.Context())
        {
            await db.MarkErasedAsync(userId, Ct);
            // Recording it again (the deletion delivered twice) changes nothing.
            await db.MarkErasedAsync(userId, Ct);
        }

        var applied = new List<string>();
        foreach (var member in new[] { userId, other })
        {
            await using var db = database.Context();
            await db.HandleOnceAsync(new ShowFollowedIntegrationEvent(member, Guid.NewGuid()), Handler, () =>
            {
                applied.Add(member);
                return Task.CompletedTask;
            }, Ct);
        }

        Assert.Equal([other], applied);
        await using var read = database.Context();
        Assert.True(await read.IsErasedAsync(userId, Ct));
        Assert.False(await read.IsErasedAsync(other, Ct));
        // Not the member's id: only something made from it.
        Assert.DoesNotContain(await read.ProcessedIntegrationEvents.Select(p => p.Handler + p.EventId).ToListAsync(Ct), row => row.Contains(userId));
    }

    [Fact]
    public async Task A_deletion_waits_for_an_event_about_the_member_that_is_being_applied()
    {
        var (applying, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        await using var first = database.Context();
        var handled = first.HandleOnceAsync(new ShowFollowedIntegrationEvent(userId, Guid.NewGuid()), Handler, async () =>
        {
            first.Plans.Add(Plan());
            applying.SetResult();
            await release.Task;
        }, Ct);
        await applying.Task;

        await using var second = database.Context();
        var erased = Task.Run(async () =>
        {
            await second.MarkErasedAsync(userId, Ct);
            return await second.Plans.Where(p => p.UserId == userId).ExecuteDeleteAsync(Ct);
        }, Ct);

        // It can't be recorded while the event's change is still unsaved; else the change would land after the delete.
        Assert.NotSame(erased, await Task.WhenAny(erased, Task.Delay(TimeSpan.FromMilliseconds(500), Ct)));
        release.SetResult();
        await handled;

        Assert.Equal(1, await erased);
        await using var read = database.Context();
        Assert.Empty(await PlansAsync(read));
    }

    [Fact]
    public async Task A_failure_after_a_bulk_delete_leaves_nothing_changed_and_the_event_unmarked()
    {
        await using (var seed = database.Context())
        {
            seed.Plans.Add(Plan());
            await seed.SaveChangesAsync(Ct);
        }
        var e = new UserDeletedIntegrationEvent(userId);

        await using (var db = database.Context())
        {
            // The delete runs at once; the handler then fails before its change is saved.
            await Assert.ThrowsAnyAsync<Exception>(() => db.HandleOnceAsync(e, Handler, async () =>
            {
                await db.Plans.Where(p => p.UserId == userId).ExecuteDeleteAsync(Ct);
                throw new InvalidOperationException("the handler failed part way");
            }, Ct));
        }

        await using (var read = database.Context())
        {
            Assert.Equal([userId], await PlansAsync(read));
            Assert.False(await read.HasProcessedAsync(e, Handler, Ct));
        }

        // The bus delivers it again, and this time it goes through.
        await using (var db = database.Context())
        {
            await db.HandleOnceAsync(e, Handler, async () =>
            {
                await db.Plans.Where(p => p.UserId == userId).ExecuteDeleteAsync(Ct);
                db.Plans.Add(Plan("-new"));
            }, Ct);
        }

        await using (var read = database.Context())
        {
            Assert.Equal([$"{userId}-new"], await PlansAsync(read));
            Assert.True(await read.HasProcessedAsync(e, Handler, Ct));
        }
    }

    [Fact]
    public async Task What_was_tracked_before_the_call_is_not_saved_with_it()
    {
        await using var db = database.Context();
        db.Plans.Add(Plan("-stray"));

        await db.HandleOnceAsync(new UserDeletedIntegrationEvent(userId), Handler, () => Task.CompletedTask, Ct);

        Assert.Empty(await PlansAsync(db));
    }
}
