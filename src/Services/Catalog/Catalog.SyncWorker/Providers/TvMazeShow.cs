using System.Text.Json.Serialization;

namespace Catalog.SyncWorker.Providers;

internal sealed record TvMazeShow
{
    public int Id { get; init; }
    public string? Name { get; init; }
    public string? Type { get; init; }
    public string? Language { get; init; }
    public List<string> Genres { get; init; } = [];
    public string? Status { get; init; }
    public DateOnly? Premiered { get; init; }
    public DateOnly? Ended { get; init; }
    public string? OfficialSite { get; init; }
    public double Weight { get; init; }
    public TvMazeChannel? Network { get; init; }
    public TvMazeChannel? WebChannel { get; init; }
    public TvMazeImage? Image { get; init; }
    public string? Summary { get; init; }
    public TvMazeRating? Rating { get; init; }
    public TvMazeSchedule? Schedule { get; init; }
    public TvMazeExternals? Externals { get; init; }

    [JsonPropertyName("_embedded")]
    public TvMazeEmbedded? Embedded { get; init; }
}
