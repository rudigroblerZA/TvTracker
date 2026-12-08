using Analytics.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Analytics.Worker.IntegrationEvents;

/// <summary>
/// Keeps Analytics' copy of shows, episodes, announced seasons and cast current from the catalog.
/// </summary>
public sealed class CatalogEventHandlers(AnalyticsContext db, TimeProvider time) :
    IIntegrationEventHandler<ShowAddedIntegrationEvent>,
    IIntegrationEventHandler<ShowUpdatedIntegrationEvent>,
    IIntegrationEventHandler<PeopleCareersUpdatedIntegrationEvent>,
    IIntegrationEventHandler<PeopleCastCreditsUpdatedIntegrationEvent>,
    IIntegrationEventHandler<ShowStatusChangedIntegrationEvent>,
    IIntegrationEventHandler<EpisodesScheduledIntegrationEvent>,
    IIntegrationEventHandler<SeasonAnnouncedIntegrationEvent>,
    IIntegrationEventHandler<ShowNanogenresChangedIntegrationEvent>
{
    /// <summary>
    /// Each show's nanogenres replace the ones held, unless a newer event already said what they are. When any
    /// changed, every stored "for you" list is due again: any member's picks can depend on any show's nanogenres.
    /// </summary>
    public Task HandleAsync(ShowNanogenresChangedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var shows = e.Shows.DistinctBy(s => s.ShowId).ToList();
            var ids = shows.Select(s => s.ShowId).ToList();
            var at = e.CreatedAt.UtcDateTime;
            var existing = await db.Nanogenres.Where(n => ids.Contains(n.ShowId)).ToDictionaryAsync(n => n.ShowId, ct);
            var changed = false;
            foreach (var show in shows)
            {
                var held = existing.TryGetValue(show.ShowId, out var row);
                if (row is null)
                {
                    row = new ShowNanogenres { ShowId = show.ShowId };
                    db.Nanogenres.Add(row);
                }
                else if (row.AsOfUtc > at)
                {
                    // A newer event already said what this show's are.
                    continue;
                }

                row.AsOfUtc = at;
                if (held && row.Names.SequenceEqual(show.Nanogenres))
                {
                    continue;
                }
                row.Names = show.Nanogenres.ToList();
                changed = true;
            }

            if (changed)
            {
                await db.MarkAllRecommendationsDueAsync(e.CreatedAt, ct);
            }
        }, ct);

    public Task HandleAsync(ShowAddedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () => UpsertShowAsync(e.CreatedAt.UtcDateTime, e.ShowId, e.Title, e.PosterUrl, e.Status, e.Genres, e.Keywords, e.CastNames, e.SimilarShowIds, e.Popularity, e.ExternalRating, e.Cast, e.Creatives, e.NetworkKnown ? e.Network : null, e.NetworkKnown, ct), ct);

    public Task HandleAsync(ShowUpdatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, () => UpsertShowAsync(e.CreatedAt.UtcDateTime, e.ShowId, e.Title, e.PosterUrl, e.Status, e.Genres, e.Keywords, e.CastNames, e.SimilarShowIds, e.Popularity, e.ExternalRating, e.Cast, e.Creatives, e.NetworkKnown ? e.Network : null, e.NetworkKnown, ct), ct);

    public Task HandleAsync(PeopleCareersUpdatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var ids = e.People.Select(p => p.PersonId).Distinct().ToList();
            var existing = await db.Careers.Where(c => ids.Contains(c.PersonId)).ToDictionaryAsync(c => c.PersonId, ct);
            foreach (var person in e.People.DistinctBy(p => p.PersonId))
            {
                if (!existing.TryGetValue(person.PersonId, out var career))
                {
                    career = new PersonCareerCopy { PersonId = person.PersonId, Name = person.Name };
                    db.Careers.Add(career);
                }

                career.Name = person.Name;
                career.Shows = person.Shows;
                career.Created = person.Created;
                career.ExecutiveProduced = person.ExecutiveProduced;
            }
        }, ct);

    /// <summary>
    /// Each person's roles replace the ones held for them.
    /// </summary>
    public Task HandleAsync(PeopleCastCreditsUpdatedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var people = e.People.DistinctBy(p => p.PersonId).ToList();
            var ids = people.Select(p => p.PersonId).ToList();
            var existing = (await db.CastCredits.Where(c => ids.Contains(c.PersonId)).ToListAsync(ct)).ToLookup(c => c.PersonId);
            foreach (var person in people)
            {
                var credits = existing[person.PersonId].ToDictionary(c => c.ShowExternalId);
                foreach (var role in person.Roles.DistinctBy(r => r.ShowExternalId))
                {
                    if (!credits.Remove(role.ShowExternalId, out var credit))
                    {
                        credit = new PersonCastCreditCopy { PersonId = person.PersonId, ShowExternalId = role.ShowExternalId, Title = role.Title };
                        db.CastCredits.Add(credit);
                    }

                    credit.ShowId = role.ShowId;
                    credit.Title = role.Title;
                    credit.PosterUrl = role.PosterUrl;
                    credit.Status = role.Status;
                    credit.Premiered = role.Premiered;
                    credit.Popularity = role.Popularity;
                    credit.Rating = role.Rating;
                    credit.Character = role.Character;
                    credit.Voice = role.Voice;
                }

                // What's left was dropped from the person's credits.
                db.CastCredits.RemoveRange(credits.Values);
            }
        }, ct);

    public Task HandleAsync(ShowStatusChangedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            if (await db.Shows.FindAsync([e.ShowId], ct) is { } show && show.StatusAsOfUtc <= at)
            {
                show.Status = e.NewStatus;
                show.StatusAsOfUtc = at;
                show.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
            }
        }, ct);

    public Task HandleAsync(EpisodesScheduledIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            // The episodes may arrive before their show (for example after a missed ShowAdded).
            if (await db.Shows.FindAsync([e.ShowId], ct) is null)
            {
                db.Shows.Add(new ShowCopy { ShowId = e.ShowId, Title = e.ShowTitle, UpdatedAtUtc = time.GetUtcNow().UtcDateTime });
            }

            var at = e.CreatedAt.UtcDateTime;
            var ids = e.Episodes.Select(x => x.EpisodeId).ToList();
            var existing = await db.Episodes.Where(x => ids.Contains(x.EpisodeId)).ToDictionaryAsync(x => x.EpisodeId, ct);

            foreach (var scheduled in e.Episodes)
            {
                if (!existing.TryGetValue(scheduled.EpisodeId, out var episode))
                {
                    episode = new EpisodeCopy { EpisodeId = scheduled.EpisodeId, ShowId = e.ShowId, Title = scheduled.Title };
                    db.Episodes.Add(episode);
                    existing[scheduled.EpisodeId] = episode;
                }
                else if (episode.AsOfUtc > at)
                {
                    // A newer schedule for it is already here.
                    continue;
                }

                episode.AsOfUtc = at;
                episode.SeasonNumber = scheduled.SeasonNumber;
                episode.EpisodeNumber = scheduled.EpisodeNumber;
                episode.Title = scheduled.Title;
                episode.AirsAtUtc = scheduled.AirsAtUtc;
                episode.RuntimeMinutes = scheduled.RuntimeMinutes;
                episode.ExternalRating = scheduled.ExternalRating;
            }
        }, ct);

    public Task HandleAsync(SeasonAnnouncedIntegrationEvent e, CancellationToken ct) =>
        HandleOnceAsync(e, async () =>
        {
            var at = e.CreatedAt.UtcDateTime;
            var season = await db.AnnouncedSeasons.FindAsync([e.ShowId, e.SeasonNumber], ct);
            if (season is null)
            {
                db.AnnouncedSeasons.Add(new AnnouncedSeason { ShowId = e.ShowId, SeasonNumber = e.SeasonNumber, PremieresAtUtc = e.PremieresAtUtc, AsOfUtc = at });
            }
            else if (season.AsOfUtc <= at)
            {
                season.PremieresAtUtc = e.PremieresAtUtc;
                season.AsOfUtc = at;
            }
        }, ct);

    private async Task UpsertShowAsync(
        DateTime at, Guid showId, string title, string? posterUrl, ShowStatus status, IReadOnlyList<string> genres,
        IReadOnlyList<string> keywords, IReadOnlyList<string> castNames, IReadOnlyList<Guid> similar, double popularity,
        double? externalRating, IReadOnlyList<CastCredit>? cast, IReadOnlyList<CreativeCredit>? creatives, string? network, bool networkKnown,
        CancellationToken ct)
    {
        var show = await db.Shows.FindAsync([showId], ct);
        if (show is null)
        {
            show = new ShowCopy { ShowId = showId, Title = title };
            db.Shows.Add(show);
        }
        else if (show.AsOfUtc > at)
        {
            // A newer event about the show is already here: this one arrived late.
            return;
        }

        show.AsOfUtc = at;
        show.Title = title;
        show.PosterUrl = posterUrl;
        // Unless a status change sent after this event got here first.
        if (show.StatusAsOfUtc <= at)
        {
            show.Status = status;
            show.StatusAsOfUtc = at;
        }
        show.Genres = genres.ToList();
        // What "shows like this" and a member's picks go by, beside the genres.
        show.Keywords = keywords.ToList();
        show.CastNames = castNames.ToList();
        show.SimilarShowIds = similar.ToList();
        show.FeaturesKnown = true;
        show.Popularity = popularity;
        show.ExternalRating = externalRating;
        show.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;

        // Events from before the network was added don't carry it; keep what we have.
        if (networkKnown)
        {
            show.Network = network;
            show.NetworkKnown = true;
        }

        // Likewise for creatives: null in older events.
        if (creatives is not null)
        {
            await db.Creatives.Where(c => c.ShowId == showId).ExecuteDeleteAsync(ct);
            db.Creatives.AddRange(creatives
                .DistinctBy(c => c.PersonId)
                .Select((c, order) => new CreativeCopy { ShowId = showId, PersonId = c.PersonId, Name = c.Name, Roles = c.Roles.ToList(), Order = order }));
            show.CreativesKnown = true;
        }

        // Events published before the cast was added carry none; keep what we have rather than clearing it. The delete
        // runs at once, but inside HandleOnceAsync's transaction, so a failed save rolls it back with the inserts.
        if (cast is not null)
        {
            await db.Cast.Where(c => c.ShowId == showId).ExecuteDeleteAsync(ct);
            db.Cast.AddRange(cast
                .DistinctBy(c => c.Name)
                .Select((c, order) => new CastCopy
                {
                    ShowId = showId,
                    PersonName = c.Name,
                    PersonId = c.PersonId,
                    Character = c.Character,
                    CharacterExternalIds = c.CharacterExternalIds.ToList(),
                    Order = order
                }));
        }
    }

    private Task HandleOnceAsync(IntegrationEvent e, Func<Task> apply, CancellationToken ct) =>
        db.HandleOnceAsync(e, InboxExtensions.HandlerName<CatalogEventHandlers>(e), apply, ct);
}
