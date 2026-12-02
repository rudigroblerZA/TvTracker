namespace Analytics.API.Apis;

/// <param name="Score">The result's score, once done.</param>
public record MyMatchDto(string Token, string State, string Role, string? OtherName, int? Score, DateTime CreatedAtUtc, DateTime? DoneAtUtc);
