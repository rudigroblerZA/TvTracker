namespace Catalog.SyncWorker.Providers;

internal sealed record TvMazePerson(int? Id, string? Name, TvMazeImage? Image, DateOnly? Birthday, DateOnly? Deathday, string? Gender, TvMazeCountry? Country);
