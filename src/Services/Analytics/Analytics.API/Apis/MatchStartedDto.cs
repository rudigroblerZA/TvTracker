namespace Analytics.API.Apis;

/// <param name="Nameable">The caller's shows a result could name, heaviest first: what they may take out before their side is used.</param>
public record MatchStartedDto(string Token, IReadOnlyList<MatchShowDto> Nameable);
