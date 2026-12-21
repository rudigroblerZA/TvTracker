using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TvTracker.Persistence;
using static TvTracker.Persistence.DatabaseMoves;

namespace Catalog.Data;

/// <summary>
/// Brings members' rows out of the databases of the services that became part of Catalog (Tracking's <c>trackingdb</c>
/// and Ratings' <c>ratingsdb</c>) into this one, once, as Catalog.API starts and before it answers anything. The
/// copying, and why it is done once, is <see cref="DatabaseMoves"/>.
/// <list type="bullet">
/// <item><b>Before anything is answered:</b> it runs in the database initializer. Were Catalog to start without the
/// rows, a member would see nothing followed, and the daily snapshots would tell the other services so.</item>
/// <item><b>What comes across:</b> what members did, the record of who was erased, their plans, and events not yet
/// sent. Not the old services' copies of the catalog or of each other, which Catalog has at first hand.</item>
/// </list>
/// </summary>
public static class MergedDatabases
{
    /// <summary>
    /// In this order: Tracking's watches come before the favourite-character votes that belong to them.
    /// </summary>
    private static readonly Source[] Sources =
    [
        new("trackingdb", [new("follows"), new("watched_episodes"), new("lists"), new("list_items"), new("user_plans"), Erased, Unsent]),
        new("ratingsdb",
        [
            new("show_ratings"), new("episode_ratings"), new("comments"), new("reactions"), new("content_flags"),
            new("community_insights"), new("insight_votes"), new("corrections"), new("moderation_actions"), new("episode_duels"),
            // A vote goes with its watch (CatalogContext): one whose watch Tracking doesn't have was already orphaned.
            new("character_votes", Keep: "exists (select 1 from watched_episodes w where w.\"UserId\" = m.\"UserId\" and w.\"EpisodeId\" = m.\"EpisodeId\")"),
            Erased, Unsent
        ])
    ];

    /// <summary>
    /// The databases this reads, for the deploy script's and the tests' sake.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } = [.. Sources.Select(s => s.Database)];

    /// <summary>
    /// Moves each old database that exists and hasn't been moved. <paramref name="db"/> is the catalog, with its
    /// schema up to date; the old databases are on the same server, under the same account.
    /// </summary>
    public static Task MoveAsync(CatalogContext db, string connectionString, TimeProvider time, ILogger logger, CancellationToken ct) =>
        DatabaseMoves.MoveAsync(db, connectionString, Sources,
            (catalog, name, ct) => catalog.MovedDatabases.AnyAsync(m => m.Name == name, ct),
            (catalog, name, rows) => catalog.MovedDatabases.Add(new MovedDatabase { Name = name, MovedAtUtc = time.GetUtcNow().UtcDateTime, Rows = rows }),
            logger, ct);
}
