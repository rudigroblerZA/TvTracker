using Catalog.Data;
using TvTracker.IntegrationEvents;

namespace Catalog.SyncWorker;

public sealed partial class CatalogSynchronizer
{
    /// <summary>
    /// ShowAdded from stored data (after the cast is synced, so credits carry person ids); also used for a replay.
    /// </summary>
    private static ShowAddedIntegrationEvent ShowAdded(Show s)
    {
        var cast = s.Cast.OrderBy(c => c.Order).ToList();
        return new(s.Id, s.Title, s.PosterUrl, s.Status, s.Genres, s.Keywords, cast.Select(c => c.Person.Name).ToList(), s.SimilarShowIds, s.Popularity,
            s.ExternalRating, cast.Select(c => new CastCredit(c.Person.Name, c.Character, c.CharacterExternalIds, c.PersonId)).ToList(),
            CreativeCredits(s), s.Network, NetworkKnown: true);
    }

    /// <summary>
    /// The show's creatives for events (empty, not null, when it has none or they're still to be backfilled).
    /// </summary>
    private static List<CreativeCredit> CreativeCredits(Show s) =>
        s.Creatives.OrderBy(c => c.Order).Select(c => new CreativeCredit(c.PersonId, c.Person.Name, c.Roles)).ToList();

    /// <summary>
    /// Career figures of people with them, for consumers that rate who made a show.
    /// </summary>
    internal static List<PeopleCareersUpdatedIntegrationEvent> CareerEvents(IEnumerable<Person> people) => people
        .Where(p => p.CareerShows is not null)
        .Select(p => new PersonCareer(p.Id, p.Name, p.CareerShows!.Value, p.CareerCreated ?? 0, p.CareerExecutiveProduced ?? 0))
        .Chunk(PeopleCareersUpdatedIntegrationEvent.MaxPeople)
        .Select(chunk => new PeopleCareersUpdatedIntegrationEvent(chunk))
        .ToList();

    /// <summary>
    /// People's roles across the provider; send at most <see cref="PeopleCastCreditsUpdatedIntegrationEvent.MaxPeople"/> at a time.
    /// </summary>
    internal static PeopleCastCreditsUpdatedIntegrationEvent CastCreditsEvent(IEnumerable<(Person Person, IEnumerable<PersonCastCredit> Credits)> people) =>
        new(people
            .Select(p => new PersonCastCredits(p.Person.Id, p.Person.Name, p.Credits
                .Select(c => new ActingRole(c.ShowExternalId, c.ShowId, c.Title, c.PosterUrl, c.Status, c.Premiered, c.Popularity, c.Rating, c.Character, c.Voice))
                .ToList()))
            .ToList());

    private static ShowUpdatedIntegrationEvent ShowUpdated(Show s)
    {
        var cast = s.Cast.OrderBy(c => c.Order).ToList();
        return new(s.Id, s.Title, s.PosterUrl, s.Status, s.Genres, s.Keywords, cast.Select(c => c.Person.Name).ToList(), s.SimilarShowIds, s.Popularity,
            s.ExternalRating, cast.Select(c => new CastCredit(c.Person.Name, c.Character, c.CharacterExternalIds, c.PersonId)).ToList(),
            CreativeCredits(s), s.Network, NetworkKnown: true);
    }

    private static EpisodesScheduledIntegrationEvent EpisodesScheduled(Show s, IEnumerable<Episode> episodes) =>
        new(s.Id, s.Title, episodes
            .Select(e => new ScheduledEpisode(e.Id, e.SeasonNumber, e.EpisodeNumber, e.Title, e.AirsAtUtc, e.RuntimeMinutes, e.ExternalRating))
            .ToList());
}
