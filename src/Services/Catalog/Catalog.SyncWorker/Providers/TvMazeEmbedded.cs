using System.Text.Json.Serialization;

namespace Catalog.SyncWorker.Providers;

internal sealed record TvMazeEmbedded
{
    public List<TvMazeEpisode> Episodes { get; init; } = [];
    public List<TvMazeSeason> Seasons { get; init; } = [];
    public List<TvMazeCastCredit> Cast { get; init; } = [];
    public List<TvMazeShowImage> Images { get; init; } = [];

    /// <summary>
    /// Set when these were fetched separately and TVmaze failed them (not part of TVmaze's JSON).
    /// </summary>
    [JsonIgnore] public bool CastMissing { get; init; }
    [JsonIgnore] public bool ImagesMissing { get; init; }
}
