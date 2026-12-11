namespace TvTracker.UI.Models;

/// <summary>
/// A show in the user's queue for Tonight's plan (see Catalog.API's TonightApi): its next unwatched episodes.
/// </summary>
public record TonightShow(Guid ShowId, string Title, string? PosterUrl, IReadOnlyList<string> Genres, WatchStatus Status,
    DateTime? LastWatchedAtUtc, int WatchedCount, IReadOnlyList<TonightEpisode> Episodes);
