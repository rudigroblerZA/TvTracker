using Analytics.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Analytics.Worker.IntegrationEvents;

/// <summary>
/// Keeps each user's latest rating of shows and episodes. Only aggregates ever leave this service.
/// </summary>
public sealed class RatingEventHandlers(AnalyticsContext db) :
    IIntegrationEventHandler<ShowRatedIntegrationEvent>,
    IIntegrationEventHandler<ShowRatingRemovedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeRatedIntegrationEvent>,
    IIntegrationEventHandler<EpisodeRatingRemovedIntegrationEvent>
{
    public Task HandleAsync(ShowRatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var rating = await db.ShowRatings.FindAsync([e.UserId, e.ShowId], ct);
            if (rating is null)
            {
                // Not one they removed after this was sent (Removals).
                if (!await db.RemovedSinceAsync(Removals.ShowRating, e.UserId, e.ShowId, e.CreatedAt, ct))
                {
                    db.ShowRatings.Add(new UserShowRating { UserId = e.UserId, ShowId = e.ShowId, Stars = e.Stars, RatedAtUtc = at });
                }
            }
            else if (rating.RatedAtUtc <= at)
            {
                (rating.Stars, rating.RatedAtUtc) = (e.Stars, at);
            }
            // A show's stars weigh in the member's picks.
            await db.MarkRecommendationsDueAsync(e.UserId, e.CreatedAt, ct);
        }, ct);

    public Task HandleAsync(ShowRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            await db.MarkRemovedAsync(Removals.ShowRating, e.UserId, e.ShowId, e.CreatedAt, ct);
            // Not a rating made after the removal was sent.
            if (await db.ShowRatings.FindAsync([e.UserId, e.ShowId], ct) is { } rating && rating.RatedAtUtc <= e.CreatedAt.UtcDateTime)
            {
                db.ShowRatings.Remove(rating);
            }
            // A show's stars weigh in the member's picks.
            await db.MarkRecommendationsDueAsync(e.UserId, e.CreatedAt, ct);
        }, ct);

    public Task HandleAsync(EpisodeRatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var rating = await db.EpisodeRatings.FindAsync([e.UserId, e.EpisodeId], ct);
            if (rating is null)
            {
                if (!await db.RemovedSinceAsync(Removals.EpisodeRating, e.UserId, e.EpisodeId, e.CreatedAt, ct))
                {
                    db.EpisodeRatings.Add(new UserEpisodeRating { UserId = e.UserId, EpisodeId = e.EpisodeId, ShowId = e.ShowId, Stars = e.Stars, RatedAtUtc = at });
                }
            }
            else if (rating.RatedAtUtc <= at)
            {
                (rating.Stars, rating.RatedAtUtc) = (e.Stars, at);
            }
        }, ct);

    public Task HandleAsync(EpisodeRatingRemovedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            await db.MarkRemovedAsync(Removals.EpisodeRating, e.UserId, e.EpisodeId, e.CreatedAt, ct);
            if (await db.EpisodeRatings.FindAsync([e.UserId, e.EpisodeId], ct) is { } rating && rating.RatedAtUtc <= e.CreatedAt.UtcDateTime)
            {
                db.EpisodeRatings.Remove(rating);
            }
        }, ct);

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<RatingEventHandlers>(e), apply, ct);
}
