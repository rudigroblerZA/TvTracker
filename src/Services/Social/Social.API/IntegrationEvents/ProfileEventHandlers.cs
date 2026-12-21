using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.IntegrationEvents;

/// <summary>
/// Keeps users' display names from Identity, and forgets a deleted user entirely.
/// </summary>
public sealed class ProfileEventHandlers(SocialContext db, TimeProvider time, Notifications.NotificationHubPush push) :
    IIntegrationEventHandler<UserRegisteredIntegrationEvent>,
    IIntegrationEventHandler<UserProfileUpdatedIntegrationEvent>,
    IIntegrationEventHandler<UserProfileSnapshotIntegrationEvent>,
    IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    // Registering says nothing about a picture: one set since (events arrive in any order) is kept.
    public Task HandleAsync(UserRegisteredIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => SetProfileAsync(e.CreatedAt.UtcDateTime, e.UserId, e.DisplayName, kept => kept, ct), ct);

    public Task HandleAsync(UserProfileUpdatedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => SetProfileAsync(e.CreatedAt.UtcDateTime, e.UserId, e.DisplayName, _ => e.Avatar, ct), ct);

    public Task HandleAsync(UserProfileSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => SetProfileAsync(e.CreatedAt.UtcDateTime, e.UserId, e.DisplayName, _ => e.Avatar, ct), ct);

    public async Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(e.UserId, ct);
        // Their phones are taken off the push service before the rows that name them go.
        foreach (var device in await db.Devices.Where(d => d.UserId == e.UserId).ToListAsync(ct))
        {
            await push.UnregisterAsync(device, ct);
        }
        // The rest in one piece: ending a round that waited only for them needs the groups they were in, which the
        // deleting takes away. Had it failed half way, a second delivery would no longer know them.
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<ProfileEventHandlers>(e), () => EraseAsync(e.UserId, ct), ct);
    }

    private async Task EraseAsync(string userId, CancellationToken ct)
    {
        await db.Activities.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Follows.Where(f => f.FollowerId == userId || f.FolloweeId == userId).ExecuteDeleteAsync(ct);
        await db.Blocks.Where(b => b.BlockerId == userId || b.BlockedId == userId).ExecuteDeleteAsync(ct);
        await db.UserShows.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Watches.Where(w => w.UserId == userId).ExecuteDeleteAsync(ct);
        await db.SharedLists.Where(l => l.UserId == userId).ExecuteDeleteAsync(ct);
        // Groups: their place, votes and invites go; what they suggested and the rounds they opened stay for the
        // others without their id, and a group they were the last of goes whole.
        var groups = await db.GroupMembers.Where(m => m.UserId == userId).Select(m => m.GroupId).ToListAsync(ct);
        await db.GroupInvites.Where(i => i.FromUserId == userId).ExecuteDeleteAsync(ct);
        await db.PickVotes.Where(v => v.UserId == userId).ExecuteDeleteAsync(ct);
        await db.PickPasses.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.PickSuggestions.Where(s => s.SuggestedByUserId == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.SuggestedByUserId, (string?)null), ct);
        await db.PickRounds.Where(r => r.OpenedByUserId == userId).ExecuteUpdateAsync(r => r.SetProperty(x => x.OpenedByUserId, (string?)null), ct);
        await Apis.PredictionsApi.RemovePlayerAsync(db, userId, leagues: null, ct);
        // A league they opened goes on for the others, without their id.
        await db.PredictionLeagues.Where(l => l.OpenedByUserId == userId).ExecuteUpdateAsync(l => l.SetProperty(x => x.OpenedByUserId, (string?)null), ct);
        await db.GroupMembers.Where(m => m.UserId == userId).ExecuteDeleteAsync(ct);
        await Apis.GroupsApi.RemoveEmptyGroupsAsync(db, groups, ct);
        // A round that was waiting only for them ends now.
        await Apis.GroupsApi.SettleAsync(db, groups, time, outbox: null, ct);
        // What they were told, and how they asked to be.
        await db.Devices.Where(d => d.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Deliveries.Where(d => d.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Inbox.Where(i => i.UserId == userId).ExecuteDeleteAsync(ct);
        await db.ShowPreferences.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.NotificationPreferences.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Profiles.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Plans.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Names and pictures arrive in any order (a snapshot can follow an update): the one Identity sent last wins, and
    /// an older one that arrives after it is left out. <paramref name="avatar"/> gives the picture from the one already kept (null for someone new), so an event
    /// that says nothing about pictures can leave it as it is.
    /// </summary>
    private async Task SetProfileAsync(DateTime at, string userId, string displayName, Func<string?, string?> avatar, CancellationToken ct)
    {
        var profile = await db.Profiles.FindAsync([userId], ct);
        var picture = avatar(profile?.Avatar);
        if (profile is null)
        {
            db.Profiles.Add(new Profile { UserId = userId, DisplayName = displayName, Avatar = picture, AsOfUtc = at, UpdatedAtUtc = time.GetUtcNow().UtcDateTime });
            return;
        }
        if (profile.AsOfUtc > at)
        {
            return;
        }
        profile.AsOfUtc = at;
        if (profile.DisplayName != displayName || profile.Avatar != picture)
        {
            profile.DisplayName = displayName;
            profile.Avatar = picture;
            profile.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        }
    }
}
