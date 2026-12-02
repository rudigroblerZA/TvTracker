using System.Text.Json.Serialization;

namespace Catalog.SyncWorker.Providers;

/// <summary>
/// An entry of /people/{id}/crewcredits?embed=show.
/// </summary>
internal sealed record TvMazeCrewCareerCredit
{
    public string? Type { get; init; }

    [JsonPropertyName("_embedded")]
    public TvMazeCrewCareerEmbedded? Embedded { get; init; }
}
