namespace TvTracker.UI.Models;

/// <summary>
/// A group the member is in (see Social.API's GroupsApi).
/// </summary>
public record GroupSummary(Guid Id, string Name, int Members, Guid? OpenRoundId);

public record GroupMember(string UserId, string DisplayName, string? Avatar, bool IsYou);

/// <param name="ShowId">Null for a round that closed with nothing picked.</param>
public record PastPick(Guid RoundId, Guid? ShowId, string? Title, string? PosterUrl, DateTime ClosedAtUtc);

public record WatchGroup(Guid Id, string Name, IReadOnlyList<GroupMember> Members, Guid? OpenRoundId, IReadOnlyList<PastPick> Picks, int MaxMembers);

public record GroupInvite(string Code, DateTime ExpiresAtUtc, Guid? GroupId);

/// <param name="Yours">The member made this invite: there is nothing for them to accept.</param>
public record InvitePreview(string FromName, string? FromAvatar, string? GroupName, bool Yours);

public record AcceptedInvite(string FromUserId, Guid? GroupId);

/// <param name="MyVote">"yes", "maybe", "no", or null before the member voted.</param>
public record PickSuggestion(Guid ShowId, string? Title, string? PosterUrl, string? SuggestedBy, bool Yours, int Yes, int Maybe, int No, string? MyVote, int ListedBy);

public record PickIdea(Guid ShowId, string? Title, string? PosterUrl, int ListedBy);

/// <summary>
/// A group's round of choosing a show: suggestions best placed first, and while it is open, ideas to suggest.
/// </summary>
public record PickRound(Guid Id, Guid GroupId, string GroupName, bool Open, DateTime OpenedAtUtc, DateTime? ClosesAtUtc, DateTime? ClosedAtUtc,
    Guid? WinnerShowId, IReadOnlyList<PickSuggestion> Suggestions, IReadOnlyList<PickIdea> Ideas, int Members, int Voted, int SuggestionsLeft);
