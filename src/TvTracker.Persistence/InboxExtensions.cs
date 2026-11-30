using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;

namespace TvTracker.Persistence;

/// <summary>
/// Idempotent consumers. A handler makes its change through <see cref="HandleOnceAsync"/>, which skips an event the
/// handler has already applied and otherwise applies it and marks it, together.
/// </summary>
public static class InboxExtensions
{
    /// <summary>
    /// Applies an event once per handler: skips it when <paramref name="handler"/> has already processed it, else runs
    /// <paramref name="apply"/>, marks the event processed and saves.
    /// <list type="bullet">
    /// <item><b>All or nothing:</b> the whole of that runs in one transaction through the execution strategy, so a
    /// handler that deletes with <c>ExecuteDelete</c> before adding rows can't be left half done by a failure at the
    /// save: either the event is applied and marked, or nothing changed and the bus's retry finds things as they were.</item>
    /// <item><b>What <paramref name="apply"/> may do:</b> database work only: change tracked entities (it needn't save),
    /// and run <c>ExecuteUpdate</c>/<c>ExecuteDelete</c>. A call to another system belongs outside it, where it
    /// doesn't hold the transaction open or get repeated with it. It can run more than once (a transient failure retries it), and the
    /// change tracker is cleared before each attempt, so it loads what it changes itself and doesn't rely on anything
    /// tracked before the call.</item>
    /// <item><b>Deleted members:</b> an event about a member (<see cref="IAboutMember"/>) whose deletion this service has
    /// recorded (<see cref="MarkErasedAsync"/>) is skipped, so one delivered late can't bring back what was removed.</item>
    /// <item><b>Outbox:</b> events <paramref name="apply"/> adds to the outbox are stored with the change; publish them
    /// after this returns.</item>
    /// </list>
    /// </summary>
    /// <param name="handler">The inbox's name for this handler (and event, where one class handles several). It keys
    /// the processed rows, so it is fixed: renaming it lets a redelivery of an event already applied be applied again.</param>
    public static Task HandleOnceAsync<TContext>(this TContext db, IntegrationEvent e, string handler, Func<Task> apply, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Already applied, or about a member whose deletion is on record: either way there is nothing to do, so
            // one look-up answers both.
            if (e is IAboutMember about ? await db.SkipAsync(e, handler, about.UserId, ct) : await db.HasProcessedAsync(e, handler, ct))
            {
                return;
            }
            await apply();
            db.MarkProcessed(e, handler);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });

    /// <summary>
    /// The handler name of the inbox row that says a member was deleted here. The row's event id is made from the
    /// member's id (<see cref="HashKey"/>), so finding it is a look-up by key, and the id itself isn't kept.
    /// </summary>
    public const string ErasedMember = "erased-member";

    /// <summary>
    /// Records that a member was deleted from this service, so that events about them are skipped from now on. A
    /// handler of the member's deletion calls it before it deletes anything. Safe to repeat.
    /// <list type="bullet">
    /// <item><b>Against an event being applied at that moment:</b> this waits for it (both take the same lock on the
    /// member), so its rows are there for the deletion that follows to remove; an event that comes after sees the
    /// record. Hence first, not last: recorded after deleting, an event could slip in between.</item>
    /// <item><b>How long it lasts:</b> as long as any inbox row (<see cref="IntegrationEventRetention.InboxDays"/>),
    /// which is far longer than an event waits to be delivered.</item>
    /// </list>
    /// </summary>
    public static Task MarkErasedAsync<TContext>(this TContext db, string userId, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = HashKey(userId);
        // One command, so one transaction when the caller has none: the lock is held until the row is in.
        return db.Database.ExecuteSqlAsync($"""
            SELECT pg_advisory_xact_lock({LockOf(key)});
            INSERT INTO processed_integration_events ("EventId", "Handler", "ProcessedAtUtc")
            VALUES ({key}, {ErasedMember}, {DateTime.UtcNow}) ON CONFLICT DO NOTHING;
            """, ct);
    }

    /// <summary>
    /// Whether this service has recorded the member's deletion. Inside a transaction it also holds the member's lock
    /// until the transaction ends, so a deletion can't be recorded between this answer and the caller's change.
    /// </summary>
    public static async Task<bool> IsErasedAsync<TContext>(this TContext db, string userId, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = await db.LockMemberAsync(userId, ct);
        return await db.ProcessedIntegrationEvents.AnyAsync(p => p.EventId == key && p.Handler == ErasedMember, ct);
    }

    /// <summary>
    /// Whether an event about a member is to be skipped: this handler has applied it already, or the member's deletion
    /// is on record. Holds the member's lock, as <see cref="IsErasedAsync"/> does.
    /// </summary>
    private static async Task<bool> SkipAsync<TContext>(this TContext db, IntegrationEvent e, string handler, string userId, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = await db.LockMemberAsync(userId, ct);
        return await db.ProcessedIntegrationEvents.AnyAsync(
            p => (p.EventId == e.Id && p.Handler == handler) || (p.EventId == key && p.Handler == ErasedMember), ct);
    }

    /// <summary>
    /// Takes the member's lock for the rest of the transaction and returns their key. Shared: events about one member
    /// don't wait for each other, only for a deletion being recorded (which takes it alone), and it for them.
    /// </summary>
    private static async Task<Guid> LockMemberAsync<TContext>(this TContext db, string userId, CancellationToken ct) where TContext : DbContext
    {
        var key = HashKey(userId);
        // Its own statement, before any look-up: a statement sees the database as it was when it started, so one that
        // waited for the lock and looked in the same breath would miss the record it waited for.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared({LockOf(key)})", ct);
        return key;
    }

    /// <summary>
    /// Remembers that a member took something back (unfollowed a show, unmarked an episode) and when the owner sent
    /// word of it, for a copy that keeps no row once it is removed. A snapshot taken before then still lists the thing,
    /// and without this the repair would take it for something missing and put it back (<see cref="RemovedSinceAsync"/>).
    /// Like the record of a deleted member, it is an inbox row keyed by a hash (of the member and the thing), so no id
    /// is kept, and it goes with the inbox's rows after <see cref="IntegrationEventRetention.InboxDays"/>; a snapshot is
    /// a day old at most. Safe to repeat; the latest time stands.
    /// </summary>
    /// <param name="kind">What was taken back, fixed per copy: it is part of the stored key.</param>
    public static Task MarkRemovedAsync<TContext>(this TContext db, string kind, string userId, Guid item, DateTimeOffset at, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = RemovalKey(userId, item);
        var handler = RemovedPrefix + kind;
        var when = at.UtcDateTime;
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO processed_integration_events ("EventId", "Handler", "ProcessedAtUtc") VALUES ({key}, {handler}, {when})
            ON CONFLICT ("EventId", "Handler") DO UPDATE SET "ProcessedAtUtc" = GREATEST(processed_integration_events."ProcessedAtUtc", EXCLUDED."ProcessedAtUtc");
            """, ct);
    }

    /// <summary>
    /// Which of <paramref name="items"/> the member took back after <paramref name="since"/> (a snapshot's time): the
    /// ones a repair from that snapshot must not put back.
    /// </summary>
    public static async Task<HashSet<Guid>> RemovedSinceAsync<TContext>(this TContext db, string kind, string userId, IReadOnlyCollection<Guid> items,
        DateTimeOffset since, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        if (items.Count == 0)
        {
            return [];
        }
        var keys = items.ToDictionary(item => RemovalKey(userId, item));
        var handler = RemovedPrefix + kind;
        var after = since.UtcDateTime;
        var ids = keys.Keys.ToList();
        var removed = await db.ProcessedIntegrationEvents.AsNoTracking()
            .Where(p => p.Handler == handler && ids.Contains(p.EventId) && p.ProcessedAtUtc > after)
            .Select(p => p.EventId)
            .ToListAsync(ct);
        return removed.Select(key => keys[key]).ToHashSet();
    }

    private const string RemovedPrefix = "removed:";

    private static Guid RemovalKey(string userId, Guid item) => HashKey($"{userId}|{item:N}");

    /// <summary>
    /// A key that stands for some text without holding it: the first half of its SHA-256.
    /// </summary>
    private static Guid HashKey(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

    private static long LockOf(Guid key) => BitConverter.ToInt64(key.ToByteArray());

    /// <summary>
    /// The inbox name for a class that handles several events: the class and the event type.
    /// </summary>
    public static string HandlerName<THandler>(IntegrationEvent e) => HandlerName(typeof(THandler).Name, e);

    /// <summary>
    /// The same under a name given outright, for a handler whose class no longer has the name its stored rows carry.
    /// </summary>
    public static string HandlerName(string handlerClass, IntegrationEvent e) => $"{handlerClass}.{e.GetType().Name}";

    /// <summary>
    /// Whether <paramref name="handler"/> has already processed the event. For a handler that can't use
    /// <see cref="HandleOnceAsync"/> (one that marks only some of the time); the rest go through that.
    /// </summary>
    public static Task<bool> HasProcessedAsync(this IIntegrationEventLogDbContext db, IntegrationEvent @event, string handler, CancellationToken cancellationToken = default) =>
        db.ProcessedIntegrationEvents.AnyAsync(p => p.EventId == @event.Id && p.Handler == handler, cancellationToken);

    public static void MarkProcessed(this IIntegrationEventLogDbContext db, IntegrationEvent @event, string handler) =>
        db.ProcessedIntegrationEvents.Add(new ProcessedIntegrationEvent
        {
            EventId = @event.Id,
            Handler = handler,
            ProcessedAtUtc = DateTime.UtcNow
        });
}
