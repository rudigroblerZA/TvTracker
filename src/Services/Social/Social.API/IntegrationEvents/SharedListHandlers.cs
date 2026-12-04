using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.IntegrationEvents;

/// <summary>
/// Keeps copies of the lists users share, from Tracking. An update older than the copy is ignored, since events can
/// arrive out of order; Tracking's daily snapshot repairs a copy that missed one.
/// </summary>
public sealed class SharedListHandlers(SocialContext db) :
    IIntegrationEventHandler<ListSharedIntegrationEvent>,
    IIntegrationEventHandler<ListUnsharedIntegrationEvent>,
    IIntegrationEventHandler<TrackingSnapshotIntegrationEvent>
{
    public Task HandleAsync(ListSharedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SharedListHandlers>(e), async () =>
        {
            var copy = await db.SharedLists.FindAsync([e.ListId], ct);
            // Not a list unshared after this was sent (Removals): an older update arriving late doesn't share it again.
            if (copy is null && await db.RemovedSinceAsync(Removals.SharedList, e.UserId, e.ListId, e.UpdatedAtUtc, ct))
            {
                return;
            }
            Apply(copy, e.ListId, e.UserId, e.Name, e.Description, e.ShowIds, e.UpdatedAtUtc);
        }, ct);

    public Task HandleAsync(ListUnsharedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SharedListHandlers>(e), async () =>
        {
            // Remembered, so neither an older update nor a snapshot taken before the unshare brings the list back.
            await db.MarkRemovedAsync(Removals.SharedList, e.UserId, e.ListId, e.UpdatedAtUtc, ct);
            await db.SharedLists.Where(l => l.ListId == e.ListId && l.UpdatedAtUtc <= e.UpdatedAtUtc.UtcDateTime).ExecuteDeleteAsync(ct);
        }, ct);

    /// <summary>
    /// Snapshots from before list sharing carry no lists (null), and change nothing.
    /// </summary>
    public Task HandleAsync(TrackingSnapshotIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<SharedListHandlers>(e), async () =>
        {
            if (e.SharedLists is not { } lists)
            {
                return;
            }

            var copies = await db.SharedLists.Where(l => l.UserId == e.UserId).ToDictionaryAsync(l => l.ListId, ct);
            // The lists unshared since the snapshot was taken, which it still names, stay away.
            var unshared = await db.RemovedSinceAsync(Removals.SharedList, e.UserId,
                lists.Select(l => l.ListId).Where(id => !copies.ContainsKey(id)).ToList(), e.TakenAtUtc, ct);
            foreach (var list in lists.Where(l => !unshared.Contains(l.ListId)))
            {
                Apply(copies.GetValueOrDefault(list.ListId), list.ListId, e.UserId, list.Name, list.Description, list.ShowIds, list.UpdatedAtUtc);
            }
            var shared = lists.Select(l => l.ListId).ToHashSet();
            db.SharedLists.RemoveRange(copies.Values.Where(l => !shared.Contains(l.ListId) && l.UpdatedAtUtc < e.TakenAtUtc.UtcDateTime));
        }, ct);

    private void Apply(SharedList? copy, Guid listId, string userId, string name, string? description, IReadOnlyList<Guid> showIds, DateTimeOffset updatedAt)
    {
        if (copy is null)
        {
            db.SharedLists.Add(new SharedList
            {
                ListId = listId,
                UserId = userId,
                Name = name,
                Description = description,
                ShowIds = showIds.ToList(),
                UpdatedAtUtc = updatedAt.UtcDateTime
            });
            return;
        }
        if (copy.UpdatedAtUtc > updatedAt.UtcDateTime)
        {
            return;
        }
        copy.Name = name;
        copy.Description = description;
        copy.ShowIds = showIds.ToList();
        copy.UpdatedAtUtc = updatedAt.UtcDateTime;
    }
}
