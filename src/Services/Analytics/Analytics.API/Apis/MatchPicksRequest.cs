namespace Analytics.API.Apis;

/// <param name="Name">The guest's first name, optional; shown on the result.</param>
public record MatchPicksRequest(IReadOnlyList<Guid> ShowIds, string? Name);
