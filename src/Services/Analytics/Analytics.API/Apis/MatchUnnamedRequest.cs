namespace Analytics.API.Apis;

/// <param name="Unnamed">Shows of the caller's a result must not name.</param>
public record MatchUnnamedRequest(IReadOnlyList<Guid> Unnamed);
