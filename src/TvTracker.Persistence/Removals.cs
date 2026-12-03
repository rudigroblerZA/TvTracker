using Microsoft.EntityFrameworkCore;

namespace TvTracker.Persistence;

/// <summary>
/// The record that a member was deleted from this service: <see cref="InboxExtensions.MarkErasedAsync"/> writes it and
/// <see cref="InboxExtensions.HandleOnceAsync"/> skips events about them from then on. Kept for good; it holds a hash
/// of the member's id, never the id, so it is not something of theirs to delete or export.
/// </summary>
public class ErasedMember
{
    public Guid Key { get; set; }

    public DateTime ErasedAtUtc { get; set; }
}

/// <summary>
/// The record that a member took something back (unfollowed a show, unmarked an episode, removed a rating), and when
/// the owning service sent word of it. See <see cref="Removals"/>. The key is a hash of the member and the thing, so
/// no id is kept.
/// </summary>
public class Removal
{
    public Guid Key { get; set; }

    /// <summary>
    /// What was taken back: one of <see cref="Removals"/>' kinds.
    /// </summary>
    public required string Kind { get; set; }

    public DateTime RemovedAtUtc { get; set; }
}

/// <summary>
/// How a copy that keeps a row for each thing a member did (follows, watched episodes, ratings) remembers what they
/// took back, once the row is gone. Without it two things bring the row back:
/// <list type="bullet">
/// <item><b>An older "did" delivered late:</b> a follow sent before the unfollow but arriving after it finds no row and
/// would add one. The handler of the "did" leaves it out when <see cref="RemovedSinceAsync"/> names it.</item>
/// <item><b>A snapshot taken before the removal:</b> it still lists the thing, and the repair would take it for
/// something missing. The repair leaves out what was removed since the snapshot was taken.</item>
/// </list>
/// A "did" and an "undid" about the same member applied at the same moment wait for each other (both take a lock on
/// the member and the kind before they look), so neither misses what the other is doing.
/// The handler of the "undid" event calls <see cref="MarkRemovedAsync"/> and deletes the row unless it is newer than
/// the event. A context that uses this maps the table with <see cref="UseRemovals"/>; its rows go with the inbox's
/// after <see cref="IntegrationEventRetention.InboxDays"/>, far longer than an event or a snapshot (a day old at most)
/// is on its way.
/// </summary>
public static class Removals
{
    // Stored in the rows: fixed.
    public const string Follow = "follow";
    public const string Watch = "watch";
    public const string ShowRating = "show-rating";
    public const string EpisodeRating = "episode-rating";
    public const string SharedList = "shared-list";

    /// <summary>
    /// Call from OnModelCreating, beside <c>UseIntegrationEventLogs</c>, in a context whose copies use this.
    /// </summary>
    public static ModelBuilder UseRemovals(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Removal>(entity =>
        {
            entity.ToTable("removals");
            entity.HasKey(r => new { r.Key, r.Kind });
            entity.Property(r => r.Kind).HasMaxLength(32);
            entity.HasIndex(r => r.RemovedAtUtc);
        });
        return modelBuilder;
    }

    /// <summary>
    /// Remembers that the member took <paramref name="item"/> back at <paramref name="at"/> (the event's time). Safe
    /// to repeat; the latest time stands.
    /// </summary>
    public static Task MarkRemovedAsync(this DbContext db, string kind, string userId, Guid item, DateTimeOffset at, CancellationToken ct)
    {
        var key = KeyOf(userId, item);
        var when = at.UtcDateTime;
        // The lock first: a "did" being applied now has looked already and is about to add its row, and the caller's
        // delete, which follows, must see that row.
        return db.Database.ExecuteSqlAsync($"""
            SELECT pg_advisory_xact_lock({LockOf(kind, userId)});
            INSERT INTO removals ("Key", "Kind", "RemovedAtUtc") VALUES ({key}, {kind}, {when})
            ON CONFLICT ("Key", "Kind") DO UPDATE SET "RemovedAtUtc" = GREATEST(removals."RemovedAtUtc", EXCLUDED."RemovedAtUtc");
            """, ct);
    }

    /// <summary>
    /// Which of <paramref name="items"/> the member took back after <paramref name="since"/> (an event's time, or a
    /// snapshot's): the ones that event or snapshot must not put back.
    /// </summary>
    public static async Task<HashSet<Guid>> RemovedSinceAsync(this DbContext db, string kind, string userId, IReadOnlyCollection<Guid> items,
        DateTimeOffset since, CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return [];
        }
        var keys = items.Distinct().ToDictionary(item => KeyOf(userId, item));
        var after = since.UtcDateTime;
        var ids = keys.Keys.ToList();
        // Its own statement, before the look-up: one that waited for a removal being recorded must see it. Held to the
        // end of the caller's transaction, so a removal that comes next waits for the row the caller adds.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockOf(kind, userId)})", ct);
        var legacy = LegacyPrefix + kind;
        var removed = await db.Set<Removal>().AsNoTracking()
            .Where(r => r.Kind == kind && ids.Contains(r.Key) && r.RemovedAtUtc > after)
            .Select(r => r.Key)
            .Concat(db.Set<ProcessedIntegrationEvent>().Where(p => p.Handler == legacy && ids.Contains(p.EventId) && p.ProcessedAtUtc > after).Select(p => p.EventId))
            .ToListAsync(ct);
        return removed.Select(key => keys[key]).ToHashSet();
    }

    /// <summary>
    /// Whether the member took <paramref name="item"/> back after <paramref name="since"/>.
    /// </summary>
    public static async Task<bool> RemovedSinceAsync(this DbContext db, string kind, string userId, Guid item, DateTimeOffset since, CancellationToken ct) =>
        (await db.RemovedSinceAsync(kind, userId, [item], since, ct)).Count > 0;

    /// <summary>
    /// How a removal was recorded before this table: an inbox row under this and the kind. Still read, for the reason
    /// given at <c>InboxExtensions.LegacyErasedMember</c>.
    /// </summary>
    internal const string LegacyPrefix = "removed:";

    private static long LockOf(string kind, string userId) => InboxExtensions.LockOf(InboxExtensions.HashKey($"{kind}|{userId}"));

    private static Guid KeyOf(string userId, Guid item) => InboxExtensions.HashKey($"{userId}|{item:N}");
}
