using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace TvTracker.Persistence;

/// <summary>
/// Brings rows out of the database of a service that became part of another into that other's database, once, as it
/// starts and before it answers anything. Which databases and tables is the service's own (Catalog's and Social's
/// <c>MergedDatabases</c>); this is the copying, and the record that a database has been moved
/// (<see cref="MovedDatabase"/>, which the service's context maps with <see cref="UseMovedDatabases"/>).
/// <list type="bullet">
/// <item><b>Once:</b> a database's rows and the service's record of the move are saved together. With the record
/// there, the database isn't read again: a second copy would put back what a member has since removed.</item>
/// <item><b>A database that isn't there</b> (a new deployment, or one already dropped) is nothing to do. One that
/// can't be read stops the service from starting, which is tried again: better late than without members' data.</item>
/// <item><b>As long as it takes:</b> no statement of a move has a time limit. A big table (a year's inbox) takes longer
/// than the usual 30 seconds, and a limit would undo the whole move at every start, so the service never came up.</item>
/// </list>
/// The old service must be stopped first, so nothing is written behind the copy (scripts/deploy.sh stops it).
/// </summary>
public static partial class DatabaseMoves
{
    /// <param name="Name">The table in the old database.</param>
    /// <param name="From">Which of the old database's rows, as a condition on them; all of them when null.</param>
    /// <param name="Keep">Which of the rows read are kept, as a condition on them as <c>m</c>; all when null.</param>
    /// <param name="As">The table's name here, when it isn't the same. Its columns are named alike in both.</param>
    public sealed record Table(string Name, string? From = null, string? Keep = null, string? As = null);

    public sealed record Source(string Database, Table[] Tables);

    /// <summary>
    /// Call from OnModelCreating in a context that brings another service's database in.
    /// </summary>
    public static ModelBuilder UseMovedDatabases(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MovedDatabase>(entity =>
        {
            entity.ToTable("moved_databases");
            entity.HasKey(m => m.Name);
            entity.Property(m => m.Name).HasMaxLength(63);
        });
        return modelBuilder;
    }

    /// <summary>Events not yet sent (EventState.Published is 1): the outbox here sends them.</summary>
    public static Table Unsent { get; } = new("integration_event_log", From: "\"State\" <> 1");

    /// <summary>Who was erased, so an event about them that arrives late is still skipped.</summary>
    public static Table Erased { get; } = new("erased_members");

    /// <summary>
    /// Moves each old database that exists and hasn't been moved. <paramref name="db"/> has its schema up to date; the
    /// old databases are on the same server, under the same account. <paramref name="moved"/> runs once a database's rows are here and before they are saved, in the same
    /// transaction: for what must be put right about them (rows of a member this service has already erased).
    /// </summary>
    public static async Task MoveAsync<TContext>(TContext db, string connectionString, IReadOnlyList<Source> sources,
        TimeProvider time, ILogger logger, CancellationToken ct, Func<TContext, CancellationToken, Task>? moved = null)
        where TContext : DbContext
    {
        foreach (var source in sources)
        {
            if (await db.Set<MovedDatabase>().AnyAsync(m => m.Name == source.Database, ct)
                || !await db.Database.SqlQuery<int>($"select 1 as \"Value\" from pg_database where datname = {source.Database}").AnyAsync(ct))
            {
                continue;
            }

            // Not pooled: a connection kept open to the old database would be in the way of dropping it.
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { Database = source.Database, Pooling = false, CommandTimeout = 0 };
            await using var old = new NpgsqlConnection(settings.ConnectionString);
            await old.OpenAsync(ct);

            // Through the context's execution strategy: a retrying one refuses a transaction begun outside it. A retry
            // starts the whole database again, from nothing tracked.
            var rows = await db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                var limit = db.Database.GetCommandTimeout();
                db.Database.SetCommandTimeout(0);
                await db.Database.OpenConnectionAsync(ct);
                try
                {
                    var here = (NpgsqlConnection)db.Database.GetDbConnection();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    long rows = 0;
                    foreach (var table in source.Tables)
                    {
                        var added = await MoveAsync(old, here, table, ct);
                        Moved(logger, added, table.Name, source.Database);
                        rows += added;
                    }
                    if (moved is not null)
                    {
                        await moved(db, ct);
                    }
                    db.Add(new MovedDatabase { Name = source.Database, MovedAtUtc = time.GetUtcNow().UtcDateTime, Rows = rows });
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return rows;
                }
                finally
                {
                    await db.Database.CloseConnectionAsync();
                    db.Database.SetCommandTimeout(limit);
                }
            }, ct);
            MovedAll(logger, source.Database, rows);
        }
    }

    /// <summary>
    /// Copies one table across, through a table of its own so a row already here is left as it is. Returns how many
    /// rows were added. A table the old database doesn't have (it predates it) is nothing to move.
    /// </summary>
    private static async Task<long> MoveAsync(NpgsqlConnection old, NpgsqlConnection here, Table table, CancellationToken ct)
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
        var (from, to) = (Quoted(table.Name), Quoted(table.As ?? table.Name));
        await ExecuteAsync(here, $"create temp table moved (like {to}) on commit drop", ct);
        await using (var reading = await old.BeginRawBinaryCopyAsync(
            $"copy (select {columns} from {from}{(table.From is null ? "" : $" where {table.From}")}) to stdout (format binary)", ct))
        await using (var writing = await here.BeginRawBinaryCopyAsync($"copy moved ({columns}) from stdin (format binary)", ct))
        {
            await reading.CopyToAsync(writing, ct);
        }
        var added = await ExecuteAsync(here,
            $"insert into {to} ({columns}) select {columns} from moved m{(table.Keep is null ? "" : $" where {table.Keep}")} on conflict do nothing", ct);
        await ExecuteAsync(here, "drop table moved", ct);
        return added;
    }

    private static string Quoted(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        return await command.ExecuteNonQueryAsync(ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Moved {Rows} rows of {Table} from {Database}")]
    private static partial void Moved(ILogger logger, long rows, string table, string database);

    [LoggerMessage(Level = LogLevel.Information, Message = "Moved {Database} into this service's database: {Rows} rows. The old database can be dropped")]
    private static partial void MovedAll(ILogger logger, string database, long rows);
}

/// <summary>
/// A database whose rows were brought into this one (<c>moved_databases</c>), when its service became part of this
/// one. The row is written with the rows it stands for, so its being here says the move is whole and isn't to be done
/// again; the deploy script drops the old database once it sees it.
/// </summary>
public class MovedDatabase
{
    public required string Name { get; set; }

    public DateTime MovedAtUtc { get; set; }

    /// <summary>
    /// How many rows came across, all tables together.
    /// </summary>
    public long Rows { get; set; }
}
