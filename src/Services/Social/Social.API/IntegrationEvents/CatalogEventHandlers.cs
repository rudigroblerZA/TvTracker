using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.IntegrationEvents;

/// <summary>
/// Keeps show titles, posters, episode numbers, air times and runtimes from the catalog, for the feed, comparing progress
/// and planning an evening for two.
/// </summary>
public sealed class CatalogEventHandlers(SocialContext db) :
    IIntegrationEventHandler<ShowAddedIntegrationEvent>,
    IIntegrationEventHandler<ShowUpdatedIntegrationEvent>,
    IIntegrationEventHandler<EpisodesScheduledIntegrationEvent>,
    IIntegrationEventHandler<EpisodeScheduledIntegrationEvent>
{
    public Task HandleAsync(ShowAddedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), () => UpsertShowAsync(e.ShowId, e.Title, e.PosterUrl, ct), ct);

    public Task HandleAsync(ShowUpdatedIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), () => UpsertShowAsync(e.ShowId, e.Title, e.PosterUrl, ct), ct);

    public Task HandleAsync(EpisodesScheduledIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), async () =>
        {
            var ids = e.Episodes.Select(x => x.EpisodeId).ToList();
            var existing = await db.Episodes.Where(x => ids.Contains(x.EpisodeId)).ToDictionaryAsync(x => x.EpisodeId, ct);
            foreach (var episode in e.Episodes)
            {
                Upsert(existing.GetValueOrDefault(episode.EpisodeId), e.ShowId, episode.EpisodeId, episode.SeasonNumber, episode.EpisodeNumber, episode.AirsAtUtc, episode.RuntimeMinutes, e.CreatedAt.UtcDateTime);
            }
        }, ct);

    public Task HandleAsync(EpisodeScheduledIntegrationEvent e, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), async () =>
            Upsert(await db.Episodes.FindAsync([e.EpisodeId], ct), e.ShowId, e.EpisodeId, e.SeasonNumber, e.EpisodeNumber, e.AirsAtUtc, e.RuntimeMinutes, e.CreatedAt.UtcDateTime), ct);

    private void Upsert(EpisodeCopy? episode, Guid showId, Guid episodeId, int season, int number, DateTimeOffset? airsAtUtc, int? runtimeMinutes, DateTime sentAtUtc)
    {
        if (episode is null)
        {
            db.Episodes.Add(new EpisodeCopy
            {
                EpisodeId = episodeId,
                ShowId = showId,
                SeasonNumber = season,
                EpisodeNumber = number,
                AirsAtUtc = airsAtUtc,
                RuntimeMinutes = runtimeMinutes,
                AsOfUtc = sentAtUtc
            });
            return;
        }
        if (sentAtUtc < episode.AsOfUtc)
        {
            // Sent before what is here: it arrived late.
            return;
        }
        episode.SeasonNumber = season;
        episode.EpisodeNumber = number;
        episode.AirsAtUtc = airsAtUtc;
        episode.RuntimeMinutes = runtimeMinutes;
        episode.AsOfUtc = sentAtUtc;
    }

    private async Task UpsertShowAsync(Guid showId, string title, string? posterUrl, CancellationToken ct)
    {
        if (await db.Shows.FindAsync([showId], ct) is { } show)
        {
            show.Title = title;
            show.PosterUrl = posterUrl;
        }
        else
        {
            db.Shows.Add(new ShowCopy { ShowId = showId, Title = title, PosterUrl = posterUrl });
        }
    }
}
