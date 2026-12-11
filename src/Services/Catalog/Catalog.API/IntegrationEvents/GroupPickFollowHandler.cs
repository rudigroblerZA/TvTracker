using Catalog.API.Services;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Catalog.API.IntegrationEvents;

/// <summary>
/// A group picked a show (<see cref="GroupPickDecidedIntegrationEvent"/>, one per member): it goes on that member's
/// list as one they plan to watch.
/// <list type="bullet">
/// <item>Only when the event says the member did not vote no: one from before picks were put on lists says neither,
/// and adds nothing. Not when they already follow it: their status stays theirs.</item>
/// <item>Not for a show the catalog no longer has.</item>
/// <item>The follow is announced as any other is (<see cref="ShowFollowedIntegrationEvent"/>): saved with it, and
/// sent straight after.</item>
/// </list>
/// </summary>
public sealed class GroupPickFollowHandler(CatalogContext db, IIntegrationEventOutbox outbox, UserCache cache, FollowMetrics? metrics = null)
    : IIntegrationEventHandler<GroupPickDecidedIntegrationEvent>
{
    public async Task HandleAsync(GroupPickDecidedIntegrationEvent e, CancellationToken ct)
    {
        if (e.VotedNo is not false)
        {
            return;
        }
        var added = false;
        await db.HandleOnceAsync(e, InboxExtensions.HandlerName<GroupPickFollowHandler>(e), async () =>
        {
            // Run again after a save that failed: what an earlier run found no longer counts.
            added = false;
            if (await db.Follows.AnyAsync(f => f.UserId == e.UserId && f.ShowId == e.ShowId, ct) || !await db.Shows.AnyAsync(s => s.Id == e.ShowId, ct))
            {
                return;
            }
            var at = e.CreatedAt.UtcDateTime;
            db.Follows.Add(new Follow { UserId = e.UserId, ShowId = e.ShowId, Status = WatchStatus.PlanToWatch, FollowedAtUtc = at, UpdatedAtUtc = at });
            outbox.Add(new ShowFollowedIntegrationEvent(e.UserId, e.ShowId));
            added = true;
        }, ct);
        if (added)
        {
            await outbox.PublishAddedAsync(ct);
            metrics?.Started(FollowSources.GroupPick);
            await cache.InvalidateAsync(e.UserId, ct);
        }
    }
}
