using Research.API.Services;

namespace Research.API.Apis;

public record SourceDto(Guid Id, int? Number, string Kind, string Url, string Title, string Excerpt, bool Included, DateTime RetrievedAtUtc);

/// <param name="Origin">"saved" (the trusted value now), "catalog" (TVmaze's, as the catalog has it) or "source".</param>
public record FactOptionDto(string Value, string Origin, Guid? SourceId, string? SourceTitle);

public record FactDto(string Key, string Label, string Kind, string? CatalogField, string? Saved, string? Catalog, IReadOnlyList<FactOptionDto> Options);

public record VersionDto(int Version, DateTime SavedAtUtc, string SavedBy);

/// <param name="Notes">What gathering couldn't do (no Wikidata item, no TMDB key, a source that didn't answer).</param>
/// <param name="DraftingSinceUtc">Set while the model drafts in the background; the page checks back until it clears.</param>
/// <param name="DraftProblem">Why the last draft failed.</param>
/// <param name="AssistantPreparedAtUtc">When the research assistant last gathered and drafted for it; null if it never did.</param>
/// <param name="AssistantReason">Why it picked the show (<see cref="RefreshReasons"/>).</param>
public record WorkspaceDto(Guid ShowId, string Title, DateTime? GatheredAtUtc, string? Draft, DateTime? DraftingSinceUtc, string? DraftProblem, IReadOnlyList<SourceDto> Sources,
    IReadOnlyList<FactDto> Facts, SavedResearchDto? Saved, IReadOnlyList<VersionDto> Versions, IReadOnlyList<string> Notes,
    string Model, bool TmdbConfigured, DateTime? AssistantPreparedAtUtc = null, string? AssistantReason = null);

public record SavedFact(string Key, string Value, Guid? SourceId);

public record SavedSource(int Number, Guid Id, string Kind, string Title, string Url, DateTime RetrievedAtUtc);

/// <param name="Source">The number of the source the value came from, as the insight cites it; null when typed by hand.</param>
public record SavedFactDto(string Key, string Label, string Kind, string Value, int? Source);

public record SavedResearchDto(Guid ShowId, int Version, string Insight, IReadOnlyList<SavedFactDto> Facts, IReadOnlyList<SavedSource> Sources,
    DateTime SavedAtUtc, string SavedBy);

public record ResearchedShowDto(Guid ShowId, string Title, int? Version, DateTime? SavedAtUtc, DateTime UpdatedAtUtc);

public record SaveRequest(string Insight, IReadOnlyList<SavedFact> Facts);

/// <param name="Outcome">"applied", "removed" (back to the provider's value) or "unchanged".</param>
public record CatalogFieldOutcome(string Key, string Field, string Outcome);

public record SaveResultDto(SavedResearchDto Saved, IReadOnlyList<CatalogFieldOutcome> Catalog);

public record AddSourceRequest(string Url);

public record IncludeRequest(bool Included);

public record DraftRequest(string? Text);
