using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TvTracker.Persistence;
using static TvTracker.Persistence.DatabaseMoves;

namespace Social.Data;

/// <summary>
/// A database whose rows were brought into this one (<c>moved_databases</c>): Notifications', when that service
/// became part of Social. The row is written with the rows it stands for, so its being here says the move is whole
/// and isn't to be done again; the deploy script drops the old database once it sees it.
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

/// <summary>
/// Brings members' rows out of Notifications' old database (<c>notificationsdb</c>) into this one, once, as Social.API
/// starts and before it answers anything. The copying, and why it is done once, is <see cref="DatabaseMoves"/>.
/// <list type="bullet">
/// <item><b>What comes across:</b> how each member asked to be told, their devices, their inbox and what is still to
/// be sent, which events the alert handlers have dealt with, the record of who was erased, and events not yet sent. The tables are named <c>notification_...</c> here.</item>
/// <item><b>What doesn't:</b> Notifications' copy of who follows which show. Social has its own
/// (<see cref="UserShow"/>), and alerts go by that now. Nor the rows of a member Social has erased but Notifications
/// hadn't yet when it was stopped: the deletion's event, heard again from the old queue, is one Social has dealt with
/// and skips, so nothing later would take them away.</item>
/// </list>
/// </summary>
public static class MergedDatabases
{
    /// <summary>
    /// In this order: an inbox item comes before the deliveries of it.
    /// </summary>
    private static readonly Source[] Sources =
    [
        new("notificationsdb",
        [
            new("preferences", As: "notification_preferences"), new("show_preferences", As: "notification_show_preferences"),
            new("devices", As: "notification_devices"), new("inbox", As: "notification_inbox"), new("deliveries", As: "notification_deliveries"),
            // Which events the alert handlers have dealt with: they keep their names here, so one heard again (a
            // crossover is sent every hour) isn't told a second time. Not the handlers of the copy that stayed behind.
            new("processed_integration_events", From: "\"Handler\" not like 'UserEventHandlers.%' and \"Handler\" <> 'UserProfileUpdatedIntegrationEvent'"),
            Erased, Unsent
        ])
    ];

    /// <summary>
    /// The databases this reads, for the deploy script's and the tests' sake.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } = [.. Sources.Select(s => s.Database)];

    /// <summary>
    /// Moves each old database that exists and hasn't been moved. <paramref name="db"/> is Social's, with its schema
    /// up to date; the old database is on the same server, under the same account.
    /// </summary>
    public static Task MoveAsync(SocialContext db, string connectionString, TimeProvider time, ILogger logger, CancellationToken ct) =>
        DatabaseMoves.MoveAsync(db, connectionString, Sources,
            (social, name, ct) => social.MovedDatabases.AnyAsync(m => m.Name == name, ct),
            (social, name, rows) => social.MovedDatabases.Add(new MovedDatabase { Name = name, MovedAtUtc = time.GetUtcNow().UtcDateTime, Rows = rows }),
            logger, ct, EraseTheErasedAsync);

    /// <summary>
    /// Runs when the old rows are here, their record of who was erased with them: either service's word is enough.
    /// </summary>
    private static async Task EraseTheErasedAsync(SocialContext db, CancellationToken ct)
    {
        var erased = await db.ErasedAmongAsync(await NotificationRows.MembersAsync(db, ct), ct);
        if (erased.Count > 0)
        {
            await NotificationRows.DeleteAsync(db, erased, ct);
        }
    }
}
