using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Social.Data;

/// <summary>
/// What a member wants to be told and how. Notifications was a service of its own; its tables are here now, each
/// named <c>notification_...</c>. Who follows a show, which alerts go by, is <see cref="UserShow"/>.
/// </summary>
public class NotificationPreferences
{
    public required string UserId { get; set; }

    // What to be told about
    public bool NewEpisodes { get; set; } = true;
    public bool NewSeasons { get; set; } = true;
    public bool StatusChanges { get; set; } = true;

    /// <summary>
    /// How a season did once it ends (Analytics' verdict). Its own switch since it's news of a different kind from a
    /// new season; existing users got their "new seasons" value, which verdicts followed before.
    /// </summary>
    public bool SeasonVerdicts { get; set; } = true;

    // How
    public bool PushEnabled { get; set; } = true;
    public bool WebPushEnabled { get; set; } = true;
    public bool EmailEnabled { get; set; }

    /// <summary>
    /// From the user's profile (UserProfileUpdated) or token.
    /// </summary>
    public string? Email { get; set; }

    /// <summary>
    /// Alerts are held during quiet hours (in the user's timezone) and sent when they end.
    /// </summary>
    public TimeOnly? QuietHoursStart { get; set; }
    public TimeOnly? QuietHoursEnd { get; set; }

    /// <summary>
    /// IANA timezone id, from the user's profile.
    /// </summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>
    /// One email a week (<c>WeeklyDigest</c>) instead of an email per alert; push alerts carry on.
    /// Needs an email address, and is off until the user turns it on.
    /// </summary>
    public bool WeeklyDigest { get; set; }

    /// <summary>
    /// The day the digest goes out, in the user's time zone.
    /// </summary>
    public DayOfWeek DigestDay { get; set; } = DayOfWeek.Sunday;

    /// <summary>
    /// The hour (0-23) it goes out from, in the user's time zone.
    /// </summary>
    public int DigestHour { get; set; } = 9;

    /// <summary>
    /// When the last digest was sent; one a week at most.
    /// </summary>
    public DateTime? LastDigestAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// When Identity sent the newest profile event applied here (time zone, address): an older one that arrives late is
    /// left out.
    /// </summary>
    public DateTime ProfileAsOfUtc { get; set; }
}

public class ShowPreference
{
    public required string UserId { get; set; }
    public Guid ShowId { get; set; }
    public bool Muted { get; set; }
}

public enum DevicePlatform
{
    Android,
    iOS,
    Web
}

public class Device
{
    public Guid Id { get; set; }
    public required string UserId { get; set; }
    public DevicePlatform Platform { get; set; }

    /// <summary>
    /// FCM or APNs token (Android / iOS), or the push service endpoint (web).
    /// </summary>
    public required string Token { get; set; }

    /// <summary>
    /// Web push subscription keys.
    /// </summary>
    public string? P256dh { get; set; }
    public string? Auth { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastSeenAtUtc { get; set; }
}

public enum NotificationKind
{
    NewEpisode,
    NewSeason,
    StatusChange,
    SeasonVerdict,
    Crossover,

    /// <summary>
    /// A friend answered the member's Taste Match. About no show: the item's link is the match.
    /// </summary>
    TasteMatch,

    /// <summary>
    /// About the member's plan: a renewal coming, a payment that failed, a refund. A message about the service they
    /// pay for, so it is emailed whatever their alert settings say.
    /// </summary>
    Billing,

    /// <summary>
    /// A group the member is in picked its next show. The item's link is the group. Last, as every new kind is:
    /// rows keep the number.
    /// </summary>
    GroupPick,

    /// <summary>
    /// Someone in a group the member is in opened a Plot twist league. The item's link is the league, as for the two
    /// kinds after it.
    /// </summary>
    PlotTwistOpened,

    /// <summary>
    /// A league locks within a day, and the member hasn't answered everything.
    /// </summary>
    PlotTwistLocksSoon,

    /// <summary>
    /// A league the member plays has all its answers. Says nothing of them.
    /// </summary>
    PlotTwistResults
}

public class InboxItem
{
    public Guid Id { get; set; }
    public required string UserId { get; set; }
    public NotificationKind Kind { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }

    /// <summary>
    /// In-app link, e.g. "/shows/{id}".
    /// </summary>
    public string? Link { get; set; }

    public Guid ShowId { get; set; }
    public Guid? EpisodeId { get; set; }

    /// <summary>
    /// The event that caused this notification; unique per user, so a redelivered event never notifies twice.
    /// </summary>
    public Guid SourceEventId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReadAtUtc { get; set; }
}

public enum DeliveryChannel
{
    Push,
    WebPush,
    Email
}

public enum DeliveryStatus
{
    Pending,
    Sent,
    Failed,
    Skipped
}

/// <summary>
/// One notification to send on one channel; the delivery worker processes these as a queue.
/// </summary>
public class Delivery
{
    public Guid Id { get; set; }
    public Guid InboxItemId { get; set; }
    public InboxItem InboxItem { get; set; } = null!;
    public required string UserId { get; set; }
    public DeliveryChannel Channel { get; set; }
    public DeliveryStatus Status { get; set; }
    public DateTime ScheduledForUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// An event whose alert, for a show's every follower, is still to be made (<c>notification_pending_alerts</c>): set
/// down as the event is heard, made and deleted by Social.API's AlertFanOutWorker. Nothing of a member is in it.
/// </summary>
public class PendingAlert
{
    /// <summary>The event's own id: one heard twice is here once.</summary>
    public Guid EventId { get; set; }

    public required string EventType { get; set; }

    /// <summary>The event, as the event bus wrote it.</summary>
    public required string Content { get; set; }

    public DateTime ReceivedAtUtc { get; set; }

    /// <summary>When it is next to be tried: now for a new one, later after a failure or while one is at it.</summary>
    public DateTime DueAtUtc { get; set; }

    public int Attempts { get; set; }
}

/// <summary>
/// A deleted member's phone, still to be taken off the push service (<c>notification_hub_removals</c>): the service has
/// it under the device's id, which is all that is kept here. Nothing says whose it was.
/// </summary>
public class HubRemoval
{
    public Guid DeviceId { get; set; }

    /// <summary>When it is next to be tried: long past for a new one.</summary>
    public DateTime DueAtUtc { get; set; }

    public int Attempts { get; set; }
}

/// <summary>
/// Everything kept about members' alerts, for when a member is deleted.
/// </summary>
public static class NotificationRows
{
    /// <summary>
    /// Deletes what these members were told and how they asked to be: devices, deliveries, inbox and preferences. Their
    /// phones are set down to be taken off the push service (<see cref="HubRemoval"/>) in the same transaction, which is the caller's.
    /// </summary>
    public static async Task DeleteAsync(SocialContext db, IReadOnlyCollection<string> userIds, CancellationToken ct)
    {
        var phones = await db.Devices.Where(d => userIds.Contains(d.UserId) && d.Platform != DevicePlatform.Web).Select(d => d.Id).ToListAsync(ct);
        foreach (var phone in phones)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO notification_hub_removals ("DeviceId", "DueAtUtc", "Attempts") VALUES ({phone}, {DateTime.UnixEpoch}, 0) ON CONFLICT DO NOTHING
                """, ct);
        }
        await db.Devices.Where(d => userIds.Contains(d.UserId)).ExecuteDeleteAsync(ct);
        await db.Deliveries.Where(d => userIds.Contains(d.UserId)).ExecuteDeleteAsync(ct);
        await db.Inbox.Where(i => userIds.Contains(i.UserId)).ExecuteDeleteAsync(ct);
        await db.ShowPreferences.Where(p => userIds.Contains(p.UserId)).ExecuteDeleteAsync(ct);
        await db.NotificationPreferences.Where(p => userIds.Contains(p.UserId)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Every member with a row in any of them.
    /// </summary>
    public static Task<List<string>> MembersAsync(SocialContext db, CancellationToken ct) =>
        db.Devices.Select(d => d.UserId)
            .Union(db.Deliveries.Select(d => d.UserId))
            .Union(db.Inbox.Select(i => i.UserId))
            .Union(db.ShowPreferences.Select(p => p.UserId))
            .Union(db.NotificationPreferences.Select(p => p.UserId))
            .ToListAsync(ct);
}
