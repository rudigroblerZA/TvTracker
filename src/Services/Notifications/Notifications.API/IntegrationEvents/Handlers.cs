using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Notifications.API.Services;
using Notifications.Data;
using TvTracker;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Notifications.API.IntegrationEvents;

/// <summary>
/// Catalog events that notify followers. Duplicates are ignored by the inbox's unique (user, event) index.
/// </summary>
public sealed class CatalogNotificationHandlers(NotificationFanOut fanOut) :
    IIntegrationEventHandler<EpisodeAiredIntegrationEvent>,
    IIntegrationEventHandler<SeasonAnnouncedIntegrationEvent>,
    IIntegrationEventHandler<ShowStatusChangedIntegrationEvent>
{
    public Task HandleAsync(EpisodeAiredIntegrationEvent e, CancellationToken ct) =>
        fanOut.NotifyFollowersAsync(e, new NotificationContent(
            NotificationKind.NewEpisode, e.ShowId, e.EpisodeId,
            e.ShowTitle,
            $"S{e.SeasonNumber:00}E{e.EpisodeNumber:00} \"{e.Title}\" is out now.",
            $"/shows/{e.ShowId}"), ct);

    public Task HandleAsync(SeasonAnnouncedIntegrationEvent e, CancellationToken ct) =>
        fanOut.NotifyFollowersAsync(e, new NotificationContent(
            NotificationKind.NewSeason, e.ShowId, null,
            $"{e.ShowTitle}: season {e.SeasonNumber} announced",
            e.PremieresAtUtc is { } date ? $"It premieres on {date:d MMMM yyyy}." : "Premiere date to be confirmed.",
            $"/shows/{e.ShowId}"), ct);

    public Task HandleAsync(ShowStatusChangedIntegrationEvent e, CancellationToken ct)
    {
        var body = e.NewStatus switch
        {
            ShowStatus.Renewed => $"{e.ShowTitle} has been renewed.",
            ShowStatus.Cancelled => $"{e.ShowTitle} has been cancelled.",
            ShowStatus.Ended => $"{e.ShowTitle} has ended.",
            _ => null
        };

        return body is null
            ? Task.CompletedTask
            : fanOut.NotifyFollowersAsync(e, new NotificationContent(
                NotificationKind.StatusChange, e.ShowId, null, e.ShowTitle, body, $"/shows/{e.ShowId}"), ct);
    }
}

/// <summary>
/// How a season that just ended did, from Analytics (<see cref="SeasonVerdictIntegrationEvent"/>), for the show's
/// followers.
/// <list type="bullet">
/// <item><b>Once per season:</b> Analytics sends a verdict when it first appears, and again only if it dropped out of
/// the show's document for a run. Each send has its own event Id but the same
/// <see cref="SeasonVerdictIntegrationEvent.VerdictId"/>, which stands in as the event's identity here, for the inbox
/// check and for the inbox items' source.</item>
/// <item><b>Preference:</b> its own, "season verdicts" (existing users started with their "new seasons" value).</item>
/// <item><b>Flag:</b> evaluated per follower by the fan-out, so a flag targeted at some users holds the verdict back
/// from the others only. While it held anyone back the verdict isn't marked processed, though it's sent only once, so
/// they get it only if it's redelivered.</item>
/// </list>
/// </summary>
public sealed class AnalyticsNotificationHandlers(NotificationFanOut fanOut)
    : IIntegrationEventHandler<SeasonVerdictIntegrationEvent>
{
    public Task HandleAsync(SeasonVerdictIntegrationEvent e, CancellationToken ct) =>
        // Events sent before VerdictId existed keep their own Id.
        fanOut.NotifyOnceAsync(e.VerdictId == Guid.Empty ? e : e with { Id = e.VerdictId }, nameof(AnalyticsNotificationHandlers),
            [new NotificationContent(NotificationKind.SeasonVerdict, e.ShowId, null, $"{e.ShowTitle}: how season {e.SeasonNumber} did",
                SeasonVerdictText(e), $"/shows/{e.ShowId}", FeatureFlags.SeasonVerdict)], ct);

    /// <summary>
    /// "Its best season yet, rated 8.6 against 8.1 for the others. The finale was a high point. 12 of 20 …"
    /// </summary>
    internal static string SeasonVerdictText(SeasonVerdictIntegrationEvent e)
    {
        var rating = e.Rating.ToString("0.0", CultureInfo.InvariantCulture);
        var others = e.OthersMedian?.ToString("0.0", CultureInfo.InvariantCulture);
        var text = e.Verdict switch
        {
            SeasonVerdicts.BestYet => $"Its best season yet, rated {rating} against {others} for the others.",
            SeasonVerdicts.WeakestYet => $"Its weakest season yet, rated {rating} against {others} for the others.",
            SeasonVerdicts.Above => $"One of its better seasons, rated {rating} against {others} for the others.",
            SeasonVerdicts.Below => $"One of its weaker seasons, rated {rating} against {others} for the others.",
            SeasonVerdicts.InLine => $"Rated {rating}, in line with its other seasons ({others}).",
            SeasonVerdicts.FirstSeason => $"Its first season rated {rating}.",
            _ => $"Rated {rating}."
        };
        text += e.Finale switch
        {
            FinaleVerdicts.Strong => " The finale was a high point.",
            FinaleVerdicts.Weak => " The finale rated below the season.",
            _ => ""
        };
        if (e.Started is { } started && e.Finished is { } finished)
        {
            text += $" {finished} of the {started} viewers here who started it have finished it.";
        }
        return text;
    }
}

/// <summary>
/// A crossover across a universe's shows starting soon (<see cref="CrossoverScheduledIntegrationEvent"/>), for the
/// followers of any of its shows: one inbox item each, however many of the shows they follow.
/// <list type="bullet">
/// <item><b>Once per crossover:</b> Catalog.API sends it every hour while it's ahead, each time with a new event Id;
/// <see cref="CrossoverScheduledIntegrationEvent.CrossoverId"/> stands in as its identity, as a season verdict's does.
/// Fanning out per show with that one identity skips anyone already told through another of the shows.</item>
/// <item><b>When, not a date:</b> the text says how many days away it starts, since one text goes to followers in
/// every time zone and a US evening is the next day in UTC.</item>
/// <item><b>Preference:</b> "new episodes", since it's about episodes airing.</item>
/// <item><b>Flag:</b> per follower, as for verdicts. While it held anyone back the crossover isn't marked processed,
/// so an hourly re-send after the flag turns on reaches them; those already told are skipped by the fan-out.</item>
/// </list>
/// </summary>
public sealed class CrossoverNotificationHandler(NotificationFanOut fanOut, TimeProvider time)
    : IIntegrationEventHandler<CrossoverScheduledIntegrationEvent>
{
    public Task HandleAsync(CrossoverScheduledIntegrationEvent e, CancellationToken ct)
    {
        if (e.Parts.Count == 0)
        {
            return Task.CompletedTask;
        }
        var body = CrossoverText(e, time.GetUtcNow());
        return fanOut.NotifyOnceAsync(e with { Id = e.CrossoverId }, nameof(CrossoverNotificationHandler),
            e.Parts.Select(p => p.ShowId).Distinct().Select(show => new NotificationContent(
                NotificationKind.Crossover, show, null, $"Crossover ahead: {e.Name}", body, $"/universes/{e.UniverseId}", FeatureFlags.CrossoverAlerts)), ct);
    }

    /// <summary>
    /// "Airs across Chicago Fire, Chicago Med and Chicago P.D., starting in 6 days."
    /// </summary>
    internal static string CrossoverText(CrossoverScheduledIntegrationEvent e, DateTimeOffset now)
    {
        var shows = e.Parts.Select(p => p.ShowTitle).Distinct().ToList();
        var across = shows.Count == 1 ? shows[0] : $"{string.Join(", ", shows[..^1])} and {shows[^1]}";
        var days = (int)Math.Ceiling((e.Parts[0].AirsAtUtc - now).TotalDays);
        var when = days <= 0 ? "today" : days == 1 ? "tomorrow" : $"in {days} days";
        return $"Airs across {across}, starting {when}. Catch up first: the watch order has every episode in sequence.";
    }
}

/// <summary>
/// Keeps the local follower list and user details current.
/// </summary>
public sealed class UserEventHandlers(NotificationsContext db, NotificationHubPush push, TimeProvider time) :
    IIntegrationEventHandler<ShowFollowedIntegrationEvent>,
    IIntegrationEventHandler<ShowUnfollowedIntegrationEvent>,
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>,
    IIntegrationEventHandler<UserRegisteredIntegrationEvent>,
    IIntegrationEventHandler<UserProfileUpdatedIntegrationEvent>,
    IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    // Once: a follow delivered again after they unfollowed mustn't bring the follower back.
    public Task HandleAsync(ShowFollowedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserEventHandlers>(e), async () =>
        {
            if (await db.Followers.FindAsync([e.ShowId, e.UserId], ct) is not { } follower)
            {
                // Not one they unfollowed after this was sent (Removals).
                if (!await db.RemovedSinceAsync(Removals.Follow, e.UserId, e.ShowId, e.CreatedAt, ct))
                {
                    db.Followers.Add(new Follower { ShowId = e.ShowId, UserId = e.UserId, FollowedAtUtc = e.CreatedAt.UtcDateTime });
                }
            }
            else
            {
                // Followed again, and the unfollow between never got here: an unfollow older than this mustn't remove it.
                follower.FollowedAtUtc = SnapshotRepair.Recorded(follower.FollowedAtUtc, e.CreatedAt);
            }
        }, ct);

    // Not a follow made after the unfollow was sent (followed again). The unfollow is remembered, so a snapshot taken
    // before it doesn't bring the follower back; that record and the delete are one change, and neither is made for a
    // member already deleted.
    public Task HandleAsync(ShowUnfollowedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserEventHandlers>(e), async () =>
        {
            await db.MarkRemovedAsync(Removals.Follow, e.UserId, e.ShowId, e.CreatedAt, ct);
            await db.Followers.Where(f => f.ShowId == e.ShowId && f.UserId == e.UserId && f.FollowedAtUtc <= e.CreatedAt.UtcDateTime).ExecuteDeleteAsync(ct);
        }, ct);

    /// <summary>
    /// Repairs who follows what from Catalog's daily snapshot, as the other copies are (<see cref="SnapshotRepair"/>):
    /// a follow whose event was lost is added, and one whose unfollow was lost is removed, so nobody goes on being told
    /// about a show they left. A follow recorded after the snapshot was taken is kept, and a show unfollowed after it was
    /// taken isn't put back.
    /// </summary>
    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserEventHandlers>(e), async () =>
        {
            var follows = SnapshotRepair.Of(await db.Followers.Where(f => f.UserId == e.UserId).ToListAsync(ct), e.Follows,
                f => f.ShowId, f => f.ShowId, f => f.FollowedAtUtc, e.TakenAtUtc);
            var left = await db.RemovedSinceAsync(Removals.Follow, e.UserId, follows.Missing.Select(f => f.ShowId).ToList(), e.TakenAtUtc, ct);
            db.Followers.AddRange(follows.Missing.Where(f => !left.Contains(f.ShowId))
                .Select(f => new Follower { ShowId = f.ShowId, UserId = e.UserId, FollowedAtUtc = e.TakenAtUtc.UtcDateTime }));
            db.Followers.RemoveRange(follows.Gone);
        }, ct);

    public Task HandleAsync(UserRegisteredIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<UserEventHandlers>(e), async () =>
        {
            var prefs = await GetOrCreatePreferencesAsync(e.UserId, ct);
            prefs.Email ??= e.Email;
        }, ct);

    public async Task HandleAsync(UserProfileUpdatedIntegrationEvent e, CancellationToken ct)
    {
        await db.HandleOnceAsync(e, nameof(UserProfileUpdatedIntegrationEvent), async () =>
        {
            var prefs = await GetOrCreatePreferencesAsync(e.UserId, ct);
            // A newer change to the profile is already here: this one arrived late.
            if (prefs.ProfileAsOfUtc > e.CreatedAt.UtcDateTime)
            {
                return;
            }
            prefs.ProfileAsOfUtc = e.CreatedAt.UtcDateTime;
            prefs.TimeZone = e.TimeZone;
            prefs.Email = e.Email ?? prefs.Email;
            prefs.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        }, ct);
    }

    public async Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(e.UserId, ct);
        foreach (var device in await db.Devices.Where(d => d.UserId == e.UserId).ToListAsync(ct))
        {
            await push.UnregisterAsync(device, ct);
        }

        await db.Devices.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Deliveries.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Inbox.Where(i => i.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Followers.Where(f => f.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.ShowPreferences.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Preferences.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
    }

    private async Task<NotificationPreferences> GetOrCreatePreferencesAsync(string userId, CancellationToken ct)
    {
        var prefs = await db.Preferences.FindAsync([userId], ct);
        if (prefs is null)
        {
            prefs = new NotificationPreferences { UserId = userId, UpdatedAtUtc = time.GetUtcNow().UtcDateTime };
            db.Preferences.Add(prefs);
        }
        return prefs;
    }
}

/// <summary>
/// A friend answered a Taste Match: one inbox item for the member who sent it, linking to the result. In the inbox
/// only (no push or email): it is an answer to something they just did, and there is no preference for it yet.
/// </summary>
public sealed class TasteMatchNotificationHandler(NotificationsContext db) : IIntegrationEventHandler<TasteMatchAnsweredIntegrationEvent>
{
    public Task HandleAsync(TasteMatchAnsweredIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<TasteMatchNotificationHandler>(e), () =>
        {
            db.Inbox.Add(new InboxItem
            {
                Id = Guid.CreateVersion7(),
                UserId = e.InviterUserId,
                Kind = NotificationKind.TasteMatch,
                Title = $"{e.FriendName ?? "Your friend"} answered your taste match",
                Body = $"{e.Score}% match. See what you have in common and what to watch together.",
                Link = $"/match/{e.Token}",
                SourceEventId = e.Id,
                CreatedAtUtc = e.CreatedAt.UtcDateTime
            });
            return Task.CompletedTask;
        }, ct);
}

/// <summary>
/// A group's pick round closed with a winner (<see cref="GroupPickDecidedIntegrationEvent"/>, one per member): one
/// inbox item for that member, linking to the group. In the inbox only, as a Taste Match answer is. Catalog puts the
/// show on their list unless they voted no on it or follow it already, so the words say no more than that: what
/// Catalog did with it isn't known here.
/// </summary>
public sealed class GroupPickNotificationHandler(NotificationsContext db) : IIntegrationEventHandler<GroupPickDecidedIntegrationEvent>
{
    public Task HandleAsync(GroupPickDecidedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<GroupPickNotificationHandler>(e), () =>
        {
            db.Inbox.Add(GroupInbox.Item(e, e.UserId, e.GroupId, $"{e.GroupName} picked {e.ShowTitle}", e.VotedNo switch
            {
                true => "That's the group's next show. You voted no, so we haven't added it to your list: open the group if you want it there.",
                false => "That's the group's next show. We've put it on your list if it wasn't there already.",
                null => "That's the group's next show. Open the group to see how the vote went and add it to your list."
            }));
            return Task.CompletedTask;
        }, ct);
}

/// <summary>
/// What a group's news looks like in a member's inbox, whatever the news: an item that links to the group.
/// </summary>
internal static class GroupInbox
{
    public static InboxItem Item(IntegrationEvent e, string userId, Guid groupId, string title, string body) => new()
    {
        Id = Guid.CreateVersion7(),
        UserId = userId,
        Kind = NotificationKind.GroupPick,
        Title = title,
        Body = body,
        Link = $"/groups/{groupId}",
        SourceEventId = e.Id,
        CreatedAtUtc = e.CreatedAt.UtcDateTime
    };
}

/// <summary>
/// News of a group for a member who wasn't there (<see cref="GroupNewsIntegrationEvent"/>): a friend added them, or a
/// round of picking a show has started. One inbox item linking to the group; in the inbox only, as the pick is. A
/// kind this build doesn't know is left out.
/// </summary>
public sealed class GroupNewsNotificationHandler(NotificationsContext db) : IIntegrationEventHandler<GroupNewsIntegrationEvent>
{
    public Task HandleAsync(GroupNewsIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<GroupNewsNotificationHandler>(e), () =>
        {
            (string Title, string Body)? text = e.Kind switch
            {
                GroupNewsIntegrationEvent.Added => ($"{e.ByName} added you to {e.GroupName}", "It's a group for picking the next show to start together. You can leave it from its page."),
                GroupNewsIntegrationEvent.RoundOpened => ($"{e.GroupName} is picking a show", $"{e.ByName} started a round. Suggest shows and vote on the group's page."),
                _ => null
            };
            if (text is var (title, body))
            {
                db.Inbox.Add(GroupInbox.Item(e, e.UserId, e.GroupId, title, body));
            }
            return Task.CompletedTask;
        }, ct);
}

/// <summary>
/// News of a Plot twist league (<see cref="PlotTwistNewsIntegrationEvent"/>): a league opened in the member's group,
/// one locks within a day, or one they play has its results. One inbox item linking to the league; in the inbox
/// only, as a group's pick is. The words say nothing of the story, of anyone's answers or of who won: the member may
/// not have watched the episode. A kind this build doesn't know is left out.
/// </summary>
public sealed class PlotTwistNotificationHandler(NotificationsContext db) : IIntegrationEventHandler<PlotTwistNewsIntegrationEvent>
{
    public Task HandleAsync(PlotTwistNewsIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<PlotTwistNotificationHandler>(e), () =>
        {
            (NotificationKind Kind, string Title, string Body)? text = e.Kind switch
            {
                PlotTwistNewsIntegrationEvent.Opened => (NotificationKind.PlotTwistOpened, $"{e.ByName ?? "Someone"} started a Plot twist league for {e.ShowTitle}",
                    $"{e.GroupName} is betting on what happens. Join in and answer before the episode airs."),
                PlotTwistNewsIntegrationEvent.LocksSoon => (NotificationKind.PlotTwistLocksSoon, $"The {e.ShowTitle} league locks within a day",
                    $"You haven't answered every question in {e.GroupName}'s league. Answers close when the episode airs."),
                PlotTwistNewsIntegrationEvent.Results => (NotificationKind.PlotTwistResults, $"Plot twist results are in for {e.ShowTitle}",
                    "Once you've watched the episode, open the league to see how you did."),
                _ => null
            };
            if (text is var (kind, title, body))
            {
                db.Inbox.Add(new InboxItem
                {
                    Id = Guid.CreateVersion7(),
                    UserId = e.UserId,
                    Kind = kind,
                    Title = title,
                    Body = body,
                    Link = $"/leagues/{e.LeagueId}",
                    SourceEventId = e.Id,
                    CreatedAtUtc = e.CreatedAt.UtcDateTime
                });
            }
            return Task.CompletedTask;
        }, ct);
}

/// <summary>
/// Something about a member's plan they should hear of (<see cref="BillingNoticeIntegrationEvent"/>): one inbox item,
/// and an email when Notifications has their address. Emailed whatever their alert settings say and outside quiet
/// hours' rules: it is about money they pay, not an alert about a show.
/// </summary>
public sealed partial class BillingNoticeHandler(NotificationsContext db, TimeProvider time, ILogger<BillingNoticeHandler> logger)
    : IIntegrationEventHandler<BillingNoticeIntegrationEvent>
{
    public Task HandleAsync(BillingNoticeIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<BillingNoticeHandler>(e), async () =>
        {
            if (Text(e) is not var (title, body))
            {
                // From a newer Financials than this: said, so it isn't lost without a trace.
                UnknownKindPassedOver(logger, e.Kind);
                return;
            }
            var item = new InboxItem
            {
                Id = Guid.CreateVersion7(),
                UserId = e.UserId,
                Kind = NotificationKind.Billing,
                Title = title,
                Body = body,
                Link = "/plan",
                SourceEventId = e.Id,
                CreatedAtUtc = e.CreatedAt.UtcDateTime
            };
            db.Inbox.Add(item);
            if (await db.Preferences.AsNoTracking().AnyAsync(p => p.UserId == e.UserId && p.Email != null && p.Email != "", ct))
            {
                db.Deliveries.Add(NotificationFanOut.NewDelivery(item, DeliveryChannel.Email, time.GetUtcNow().UtcDateTime));
            }
        }, ct);

    /// <summary>
    /// What a notice says; null for a kind this version doesn't know.
    /// </summary>
    internal static (string Title, string Body)? Text(BillingNoticeIntegrationEvent e)
    {
        var plan = Plans.Name(e.Plan);
        var date = e.At?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        var amount = e.Amount is { } a ? $"{a.ToString("0.00", CultureInfo.InvariantCulture)} {e.Currency}".TrimEnd() : null;
        return e.Kind switch
        {
            BillingNotices.RenewsSoon => ($"Your {plan} plan renews on {date}",
                $"{amount ?? "It"} will be charged then for another year. To stop that, cancel on the plan page before {date}: you keep {plan} until then."),
            BillingNotices.StillSubscribed => ($"Your {plan} plan is still running",
                $"{amount ?? "It"} is charged every month{(date is null ? "" : $"; the next payment is on {date}")}. To stop, cancel on the plan page: you keep {plan} until the month you paid for ends."),
            BillingNotices.PaymentFailed => ($"The payment for your {plan} plan didn't go through",
                $"It will be tried again over the next few days. Check your card on the plan page{(date is null ? "" : $": without a payment, {plan} ends after {date}")}."),
            BillingNotices.Refunded => ("A payment was refunded",
                $"{amount ?? "Your payment"} for {plan} went back to how you paid. The plan page shows what you're on now."),
            _ => null
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A billing notice of a kind this version doesn't know ({Kind}) was passed over")]
    private static partial void UnknownKindPassedOver(ILogger logger, string kind);
}
