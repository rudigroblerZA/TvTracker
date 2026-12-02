namespace Catalog.SyncWorker.Providers;

internal sealed record TvMazeSeason(int Number, string? Name, DateOnly? PremiereDate, string? Summary);
