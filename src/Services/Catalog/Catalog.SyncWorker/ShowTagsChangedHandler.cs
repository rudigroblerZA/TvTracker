using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Catalog.SyncWorker;

/// <summary>
/// Stores Analytics' show tags on the shows, for search's tag filter.
/// </summary>
public sealed class ShowTagsChangedHandler(CatalogContext db) : IIntegrationEventHandler<ShowTagsChangedIntegrationEvent>
{
    public async Task HandleAsync(ShowTagsChangedIntegrationEvent e, CancellationToken ct = default)
    {
        await db.HandleOnceAsync(e, nameof(ShowTagsChangedHandler), async () =>
        {
            var tagsById = e.Shows.DistinctBy(s => s.ShowId).ToDictionary(s => s.ShowId, s => s.Tags);
            var ids = tagsById.Keys.ToList();
            var shows = await db.Shows.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
            foreach (var show in shows)
            {
                var tags = tagsById[show.Id].ToList();
                if (!show.Tags.SequenceEqual(tags))
                {
                    show.Tags = tags;
                }
            }
        }, ct);
    }
}
