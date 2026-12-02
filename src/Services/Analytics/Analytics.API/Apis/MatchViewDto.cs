namespace Analytics.API.Apis;

/// <param name="State">"open" (waiting for the friend) or "done".</param>
/// <param name="You">"inviter" or "friend" when the caller is signed in as one of the two; null otherwise.</param>
/// <param name="Result">The result, once done.</param>
/// <param name="Nameable">For a signed-in friend on an open match: their shows a result could name. Null otherwise.</param>
/// <param name="GuestKey">Given once, to the guest who just answered: lets that device delete the match, or attach it to an
/// account made afterwards.</param>
/// <param name="OtherUserId">The other member, told only to the two of them and only when both are members: for planning an
/// evening together.</param>
/// <param name="MinPicks">How many shows a guest must pick, and may at most: the page's picker goes by these.</param>
public record MatchViewDto(string Token, string State, string? InviterName, string? FriendName, string? You, TasteMatchDto? Result,
    IReadOnlyList<MatchShowDto>? Nameable = null, string? GuestKey = null, string? OtherUserId = null,
    int MinPicks = TasteMatch.MinPicks, int MaxPicks = TasteMatch.MaxPicks);
