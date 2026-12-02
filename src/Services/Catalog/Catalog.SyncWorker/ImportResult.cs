namespace Catalog.SyncWorker;

/// <param name="Title">The show's title; null when the provider has no such show.</param>
public readonly record struct ImportResult(ImportOutcome Outcome, string? Title);
