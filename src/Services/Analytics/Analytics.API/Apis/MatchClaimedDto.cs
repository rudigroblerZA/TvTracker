namespace Analytics.API.Apis;

/// <param name="Picks">The shows the guest picked, for offering as follows.</param>
public record MatchClaimedDto(MatchViewDto Match, IReadOnlyList<MatchShowDto> Picks);
