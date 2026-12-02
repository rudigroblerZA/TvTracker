namespace Catalog.SyncWorker.Providers;

internal sealed record TvMazeSchedule
{
    public List<string> Days { get; init; } = [];
}
