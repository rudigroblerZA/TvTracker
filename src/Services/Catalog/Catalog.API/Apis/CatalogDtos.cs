using Catalog.Data;
using TvTracker.IntegrationEvents;

namespace Catalog.API.Apis;

/// <param name="TitleCount">For a search by term: how many of the results match by title (they come first); the rest
/// are similar in meaning. Null when there's no such split.</param>
public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount, int? TitleCount = null);

/// <summary>
/// A person found by name, with the shows they're best known for (most popular first).
/// </summary>
public record PersonMatchDto(Guid Id, string Name, string? PhotoUrl, IReadOnlyList<string> KnownFor);

/// <summary>
/// How much the catalog holds, for the landing page.
/// </summary>
public record CatalogNumbersDto(int Shows, int Episodes, int People);

public record ShowSummaryDto(
    Guid Id,
    string Title,
    string? PosterUrl,
    int? Year,
    ShowStatus Status,
    string? Network,
    IReadOnlyList<string> Genres);

public record SeasonSummaryDto(int Number, string Name, int EpisodeCount, DateTimeOffset? PremieresAtUtc);

/// <param name="TrailShows">Shows on the character's trail (<see cref="CharacterApi"/>), this one included; 2 or more
/// means the actor plays the character elsewhere too.</param>
public record CastMemberDto(string Name, string? Character, string? PhotoUrl, Guid PersonId, int TrailShows = 0);

/// <summary>
/// A show someone appears in, with the character they play.
/// </summary>
public record PersonCreditDto(ShowSummaryDto Show, string? Character);

/// <param name="Credits">Their shows in the catalog, newest first.</param>
/// <param name="Career">Their career behind the camera, from the provider; null when not known.</param>
/// <param name="Made">Catalog shows they created or executive produced, most popular first.</param>
public record PersonDetailDto(
    Guid Id,
    string Name,
    string? PhotoUrl,
    DateOnly? Birthday,
    DateOnly? Deathday,
    string? Gender,
    string? Country,
    IReadOnlyList<PersonCreditDto> Credits,
    CareerDto? Career = null,
    IReadOnlyList<MadeCreditDto>? Made = null);

/// <summary>
/// A show someone made, with their roles on it ("Creator", "Developer", "Executive Producer").
/// </summary>
public record MadeCreditDto(ShowSummaryDto Show, IReadOnlyList<string> Roles);

/// <summary>
/// Someone who made a show.
/// </summary>
/// <param name="Roles">"Creator", "Developer" and/or "Executive Producer".</param>
/// <param name="OtherShows">Other catalog shows they made, most popular first.</param>
public record CreativeDto(Guid PersonId, string Name, string? PhotoUrl, IReadOnlyList<string> Roles, CareerDto? Career,
    IReadOnlyList<ShowRefDto> OtherShows);

/// <param name="Shows">Shows they're credited on behind the camera, across the provider (TVmaze), not just this catalog.</param>
/// <param name="Prolific">At least <see cref="CareerDto.ProlificMinShows"/> shows.</param>
/// <param name="NotableShows">Their best-known shows, most popular first (titles; many aren't in the catalog).</param>
public record CareerDto(int Shows, int Created, int ExecutiveProduced, bool Prolific, IReadOnlyList<string> NotableShows)
{
    /// <summary>
    /// Behind-the-camera credits on this many shows make a "prolific" creator or producer (Dick Wolf has 57).
    /// </summary>
    public const int ProlificMinShows = 10;

    public static CareerDto? For(Person person, string? excludeTitle = null) => person.CareerShows is { } shows
        ? new CareerDto(shows, person.CareerCreated ?? 0, person.CareerExecutiveProduced ?? 0, shows >= ProlificMinShows,
            person.CareerNotableShows.Where(t => t != excludeTitle).ToList())
        : null;
}

public record ShowRefDto(Guid Id, string Title);

/// <param name="Url">The show's page on the service when known (on a phone it opens the service's app), else a search
/// of the service for the show, else the service's site.</param>
/// <param name="Link">What <paramref name="Url"/> opens; null without one.</param>
public record WatchProviderDto(string ProviderName, WatchProviderType Type, string? Url, WatchLink? Link = null);

/// <param name="JustWatchUrl">The show's page on justwatch.com when the region's where-to-watch is JustWatch's (even an
/// empty list: not streaming there): the credit to show beside it. Null when it's the catalog's own guess.</param>
public record ShowDetailDto(
    Guid Id,
    string Title,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    DateOnly? FirstAirDate,
    ShowStatus Status,
    string? Network,
    IReadOnlyList<string> Genres,
    IReadOnlyList<SeasonSummaryDto> Seasons,
    IReadOnlyList<CastMemberDto> Cast,
    string Region,
    IReadOnlyList<WatchProviderDto> WatchProviders,
    EpisodeDto? NextEpisode,
    EpisodeDto? LastEpisode,
    IReadOnlyList<CreativeDto>? Creatives = null,
    string? BannerUrl = null,
    IReadOnlyList<NanogenreRefDto>? Nanogenres = null,
    string? Source = null,
    string? ExternalId = null,
    string? JustWatchUrl = null,
    TmdbRatingDto? Tmdb = null);

/// <summary>
/// What TMDB's users rate the show: shown beside the app's own rating, with a link to the show's page there.
/// </summary>
/// <param name="Average">0 to 10.</param>
public record TmdbRatingDto(double Average, int Votes, string Url)
{
    /// <summary>
    /// Fewer votes than this say too little to show.
    /// </summary>
    public const int MinVotes = 10;

    public static TmdbRatingDto? Of(int? id, double? rating, int? votes) =>
        id is { } tmdb && rating is { } average && votes is { } count && count >= MinVotes
            ? new TmdbRatingDto(Math.Round(average, 1), count, $"https://www.themoviedb.org/tv/{tmdb}")
            : null;
}

/// <summary>
/// A nanogenre the show is in (see <see cref="Catalog.Data.Nanogenre"/>), most specific first.
/// </summary>
public record NanogenreRefDto(string Slug, string Name);

public record EpisodeDto(
    Guid Id,
    Guid ShowId,
    int SeasonNumber,
    int EpisodeNumber,
    string Title,
    string? Overview,
    DateTimeOffset? AirsAtUtc,
    int? RuntimeMinutes,
    EpisodeLabel Label);

/// <summary>
/// Premiere = first episode of a season; finale = last scheduled episode of a season.
/// </summary>
public enum EpisodeLabel
{
    None,
    SeriesPremiere,
    SeasonPremiere,
    SeasonFinale
}

public record SeasonDetailDto(Guid ShowId, int Number, string Name, string? Overview, DateTimeOffset? PremieresAtUtc, IReadOnlyList<EpisodeDto> Episodes);

public record ScheduleItemDto(Guid ShowId, string ShowTitle, string? PosterUrl, EpisodeDto Episode);

public static class CatalogMappings
{
    public static ShowSummaryDto ToSummary(this Show s) =>
        new(s.Id, s.Title, s.PosterUrl, s.FirstAirDate?.Year, s.Status, s.Network, s.Genres);

    public static EpisodeDto ToDto(this Episode e, EpisodeLabel label = EpisodeLabel.None) =>
        new(e.Id, e.ShowId, e.SeasonNumber, e.EpisodeNumber, e.Title, e.Overview, e.AirsAtUtc, e.RuntimeMinutes, label);

    /// <summary>
    /// Labels premieres and finales, given all of the season's episodes.
    /// </summary>
    public static EpisodeLabel LabelFor(Episode episode, IReadOnlyCollection<Episode> seasonEpisodes)
    {
        if (episode.EpisodeNumber == 1)
        {
            return episode.SeasonNumber == 1 ? EpisodeLabel.SeriesPremiere : EpisodeLabel.SeasonPremiere;
        }

        var last = seasonEpisodes.Max(e => e.EpisodeNumber);
        return episode.EpisodeNumber == last && seasonEpisodes.Count > 1 ? EpisodeLabel.SeasonFinale : EpisodeLabel.None;
    }
}
