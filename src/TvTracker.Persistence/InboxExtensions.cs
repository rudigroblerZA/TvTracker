using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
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
            db.MarkProcessed(e, handler, db.Clock());
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });

    /// <summary>
    /// Records that a member was deleted from this service (<see cref="ErasedMember"/>), so that events about them are
    /// skipped from now on. A handler of the member's deletion calls it before it deletes anything. Safe to repeat.
    /// <list type="bullet">
    /// <item><b>Against an event being applied at that moment:</b> this waits for it (both take the same lock on the
    /// member), so its rows are there for the deletion that follows to remove; an event that comes after sees the
    /// record. Hence first, not last: recorded after deleting, an event could slip in between.</item>
    /// <item><b>How long it lasts:</b> for good. The row holds a hash of the id, not the id.</item>
    /// </list>
    /// </summary>
    public static Task MarkErasedAsync<TContext>(this TContext db, string userId, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = HashKey(userId);
        // One command, so one transaction when the caller has none: the lock is held until the row is in.
        return db.Database.ExecuteSqlAsync($"""
            SELECT pg_advisory_xact_lock({LockOf(key)});
            INSERT INTO erased_members ("Key", "ErasedAtUtc") VALUES ({key}, {db.Clock().GetUtcNow().UtcDateTime}) ON CONFLICT DO NOTHING;
            """, ct);
    }

    /// <summary>
    /// Which of these members this service has recorded the deletion of. For rows that arrive in bulk from elsewhere
    /// (a merged service's database), where there is no event per member to skip.
    /// </summary>
    public static async Task<List<string>> ErasedAmongAsync<TContext>(this TContext db, IEnumerable<string> userIds, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var erased = await db.Set<ErasedMember>().Select(m => m.Key)
            .Union(db.ProcessedIntegrationEvents.Where(p => p.Handler == LegacyErasedMember).Select(p => p.EventId))
            .ToHashSetAsync(ct);
        return [.. userIds.Where(id => erased.Contains(HashKey(id)))];
    }

    /// <summary>
    /// Whether this service has recorded the member's deletion. Inside a transaction it also holds the member's lock
    /// until the transaction ends, so a deletion can't be recorded between this answer and the caller's change.
    /// </summary>
    public static async Task<bool> IsErasedAsync<TContext>(this TContext db, string userId, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = await db.LockMemberAsync(userId, ct);
        return await db.Set<ErasedMember>().AnyAsync(m => m.Key == key, ct)
            || await db.ProcessedIntegrationEvents.AnyAsync(p => p.EventId == key && p.Handler == LegacyErasedMember, ct);
    }

    /// <summary>
    /// Refuses (401) a request from a member whose deletion this service has recorded. Their access token stays valid
    /// until it runs out, on every browser and phone they were signed in on, and a page loaded with it would otherwise
    /// put rows of theirs back. After authentication; a visitor's request isn't looked up.
    /// </summary>
    public static IApplicationBuilder UseErasedMemberCheck<TContext>(this IApplicationBuilder app) where TContext : DbContext, IIntegrationEventLogDbContext =>
        app.Use(async (http, next) =>
        {
            // A look-up by key and no lock: this turns away whoever comes after the deletion, not one going on beside it.
            if (http.User.FindFirst("sub")?.Value is { } userId && HashKey(userId) is var key
                && await http.RequestServices.GetRequiredService<TContext>().Set<ErasedMember>().AnyAsync(m => m.Key == key, http.RequestAborted))
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(http);
        });

    /// <summary>
    /// Whether an event about a member is to be skipped: this handler has applied it already, or the member's deletion
    /// is on record. One look-up for both. Holds the member's lock, as <see cref="IsErasedAsync"/> does.
    /// </summary>
    private static async Task<bool> SkipAsync<TContext>(this TContext db, IntegrationEvent e, string handler, string userId, CancellationToken ct)
        where TContext : DbContext, IIntegrationEventLogDbContext
    {
        var key = await db.LockMemberAsync(userId, ct);
        return await db.ProcessedIntegrationEvents
            .Where(p => (p.EventId == e.Id && p.Handler == handler) || (p.EventId == key && p.Handler == LegacyErasedMember))
            .Select(p => p.EventId)
            .Concat(db.Set<ErasedMember>().Where(m => m.Key == key).Select(m => m.Key))
            .AnyAsync(ct);
    }

    /// <summary>
    /// How a member's deletion was recorded before <see cref="ErasedMember"/> had a table: an inbox row under this
    /// name. The <c>MemberRecords</c> migration moved those rows, but a copy of a service still on the build before it
    /// goes on writing them until it is replaced, so they are still read. To be removed, with
    /// <see cref="Removals.LegacyPrefix"/>, once no deployment runs that build (the inbox drops the rows after
    /// <see cref="IntegrationEventRetention.InboxDays"/> in any case).
    /// </summary>
    private const string LegacyErasedMember = "erased-member";

    /// <summary>
    /// Takes the member's lock for the rest of the transaction and returns their key. Alone, not shared: with more
    /// than one copy of a service two events about one member would otherwise be applied at once, and a handler that
    /// reads a row and writes it back (a count, an as-of time) would lose one of the two changes. They wait for each
    /// other, and for a deletion being recorded, which takes the same lock.
    /// </summary>
    private static async Task<Guid> LockMemberAsync<TContext>(this TContext db, string userId, CancellationToken ct) where TContext : DbContext
    {
        var key = HashKey(userId);
        // Its own statement, before any look-up: a statement sees the database as it was when it started, so one that
        // waited for the lock and looked in the same breath would miss the record it waited for.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockOf(key)})", ct);
        return key;
    }

    /// <summary>
    /// A key that stands for some text without holding it: the first half of its SHA-256.
    /// </summary>
    internal static Guid HashKey(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

    internal static long LockOf(Guid key) => BitConverter.ToInt64(key.ToByteArray());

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

    public static void MarkProcessed(this IIntegrationEventLogDbContext db, IntegrationEvent @event, string handler, TimeProvider time) =>
        db.ProcessedIntegrationEvents.Add(new ProcessedIntegrationEvent
        {
            EventId = @event.Id,
            Handler = handler,
            ProcessedAtUtc = time.GetUtcNow().UtcDateTime
        });

    /// <summary>
    /// The clock of the service the context belongs to, so that the times written here and the retention that reads
    /// them (<see cref="IntegrationEventRetention"/>) go by the same one. The system's for a context made by hand,
    /// which has no services to ask.
    /// </summary>
    private static TimeProvider Clock(this DbContext db) =>
        db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetService<TimeProvider>()
        ?? TimeProvider.System;
}
