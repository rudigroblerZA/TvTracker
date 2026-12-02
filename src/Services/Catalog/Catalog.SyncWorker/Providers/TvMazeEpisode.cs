namespace Catalog.SyncWorker.Providers;

internal sealed record TvMazeEpisode(int Id, string? Name, int? Season, int? Number, DateTimeOffset? Airstamp, int? Runtime, string? Summary, TvMazeRating? Rating);
