namespace TvTracker.UI.Models;

public record ShowDetail(Guid Id, string Title, string? Overview, string? PosterUrl, string? BackdropUrl, DateOnly? FirstAirDate,
    ShowStatus Status, string? Network, IReadOnlyList<string> Genres, IReadOnlyList<SeasonSummary> Seasons,
    IReadOnlyList<CastMember> Cast, string Region, IReadOnlyList<WatchProvider> WatchProviders, Episode? NextEpisode, Episode? LastEpisode,
    IReadOnlyList<Creative>? Creatives, string? BannerUrl = null, IReadOnlyList<NanogenreRef>? Nanogenres = null, string? JustWatchUrl = null,
    TmdbRating? Tmdb = null);

/// <summary>
/// What TMDB's users rate the show (0 to 10), how many voted, and the show's page there.
/// </summary>
public record TmdbRating(double Average, int Votes, string Url);
