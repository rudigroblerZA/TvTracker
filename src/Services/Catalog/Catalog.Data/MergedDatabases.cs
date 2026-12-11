using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Catalog.Data;

/// <summary>
/// Brings members' rows out of the databases of the services that became part of Catalog (Tracking's <c>trackingdb</c>
/// and Ratings' <c>ratingsdb</c>) into this one, once, as Catalog.API starts and before it answers anything.
/// <list type="bullet">
/// <item><b>Once:</b> a database's rows and its <see cref="MovedDatabase"/> row are saved together. With the row
/// there, the database isn't read again: a second copy would put back what a member has since removed.</item>
/// <item><b>Before anything is answered:</b> it runs in the database initializer. Were Catalog to start without the
/// rows, a member would see nothing followed, and the daily snapshots would tell the other services so.</item>
/// <item><b>What comes across:</b> what members did, the record of who was erased, their plans, and events not yet
/// sent. Not the old services' copies of the catalog or of each other, which Catalog has at first hand.</item>
/// <item><b>A database that isn't there</b> (a new deployment, or one already dropped) is nothing to do. One that
/// can't be read stops Catalog from starting, which is tried again: better late than without members' data.</item>
/// </list>
/// The old services must be stopped first, so nothing is written behind the copy (scripts/deploy.sh stops them).
/// </summary>
public static partial class MergedDatabases
{
    /// <param name="Name">The table, named alike in both databases.</param>
    /// <param name="From">Which of the old database's rows, as a condition on them; all of them when null.</param>
    /// <param name="Keep">Which of the rows read are kept, as a condition on them as <c>m</c>; all when null.</param>
    private sealed record Table(string Name, string? From = null, string? Keep = null);

    private sealed record Source(string Database, Table[] Tables);

    // Not yet sent (EventState.Published is 1): Catalog's outbox sends them.
    private static readonly Table Unsent = new("integration_event_log", From: "\"State\" <> 1");

    private static readonly Table Erased = new("erased_members");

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
    public static async Task MoveAsync(CatalogContext db, string connectionString, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        foreach (var source in Sources)
        {
            if (await db.MovedDatabases.AnyAsync(m => m.Name == source.Database, ct)
                || !await db.Database.SqlQuery<int>($"select 1 as \"Value\" from pg_database where datname = {source.Database}").AnyAsync(ct))
            {
                continue;
            }

            // Not pooled: a connection kept open to the old database would be in the way of dropping it.
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { Database = source.Database, Pooling = false };
            await using var old = new NpgsqlConnection(settings.ConnectionString);
            await old.OpenAsync(ct);

            // Through the context's execution strategy: a retrying one (as Catalog.API's is) refuses a transaction
            // begun outside it. A retry starts the whole database again, from nothing tracked.
            var rows = await db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await db.Database.OpenConnectionAsync(ct);
                try
                {
                    var catalog = (NpgsqlConnection)db.Database.GetDbConnection();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    long rows = 0;
                    foreach (var table in source.Tables)
                    {
                        var moved = await MoveAsync(old, catalog, table, ct);
                        Moved(logger, moved, table.Name, source.Database);
                        rows += moved;
                    }
                    db.MovedDatabases.Add(new MovedDatabase { Name = source.Database, MovedAtUtc = time.GetUtcNow().UtcDateTime, Rows = rows });
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return rows;
                }
                finally
                {
                    await db.Database.CloseConnectionAsync();
                }
            }, ct);
            MovedAll(logger, source.Database, rows);
        }
    }

    /// <summary>
    /// Copies one table across, through a table of its own so a row already here is left as it is. Returns how many
    /// rows were added. A table the old database doesn't have (it predates it) is nothing to move.
    /// </summary>
    private static async Task<long> MoveAsync(NpgsqlConnection old, NpgsqlConnection catalog, Table table, CancellationToken ct)
    {
        var names = new List<string>();
        await using (var ask = new NpgsqlCommand(
            "select column_name from information_schema.columns where table_schema = current_schema() and table_name = $1 order by ordinal_position", old))
        {
            ask.Parameters.AddWithValue(table.Name);
            await using var reader = await ask.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                names.Add(reader.GetString(0));
            }
        }
        if (names.Count == 0)
        {
            return 0;
        }

        // Named, not by position: the two tables' columns needn't be in the same order.
        var columns = string.Join(", ", names.Select(Quoted));
        var name = Quoted(table.Name);
        await ExecuteAsync(catalog, $"create temp table moved (like {name}) on commit drop", ct);
        await using (var reading = await old.BeginRawBinaryCopyAsync(
            $"copy (select {columns} from {name}{(table.From is null ? "" : $" where {table.From}")}) to stdout (format binary)", ct))
        await using (var writing = await catalog.BeginRawBinaryCopyAsync($"copy moved ({columns}) from stdin (format binary)", ct))
        {
            await reading.CopyToAsync(writing, ct);
        }
        var added = await ExecuteAsync(catalog,
            $"insert into {name} ({columns}) select {columns} from moved m{(table.Keep is null ? "" : $" where {table.Keep}")} on conflict do nothing", ct);
        await ExecuteAsync(catalog, "drop table moved", ct);
        return added;
    }

    private static string Quoted(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Moved {Rows} rows of {Table} from {Database}")]
    private static partial void Moved(ILogger logger, long rows, string table, string database);

    [LoggerMessage(Level = LogLevel.Information, Message = "Moved {Database} into the catalog's database: {Rows} rows. The old database can be dropped")]
    private static partial void MovedAll(ILogger logger, string database, long rows);
}
