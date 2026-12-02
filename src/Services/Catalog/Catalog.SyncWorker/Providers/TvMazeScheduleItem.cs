using System.Text.Json.Serialization;

namespace Catalog.SyncWorker.Providers;

// TVmaze response shapes (only the fields the catalog uses).

internal sealed record TvMazeScheduleItem
{
    /// <summary>
    /// Set on the country schedule.
    /// </summary>
    public TvMazeShow? Show { get; init; }

    /// <summary>
    /// Set on the web (streaming) schedule.
    /// </summary>
    [JsonPropertyName("_embedded")]
    public TvMazeScheduleEmbedded? Embedded { get; init; }
}
