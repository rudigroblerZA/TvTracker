namespace Social.Data;

/// <summary>
/// A small circle that picks what to watch next together: housemates, a couple, a group chat. Every member is equal:
/// anyone in it can invite, open a round and close one. A group nobody is left in is deleted.
/// </summary>
public class WatchGroup
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class WatchGroupMember
{
    public Guid GroupId { get; set; }
    public required string UserId { get; set; }
    public DateTime JoinedAtUtc { get; set; }

    /// <summary>
    /// Whether this member made the group and has been in it since. It goes with their place when they leave, and
    /// nobody takes it over.
    /// </summary>
    public bool MadeIt { get; set; }
}

/// <summary>
/// A link one member sends another. Accepting it makes the two follow each other, and, when it names a group, adds
/// whoever accepts to the group.
/// </summary>
public class GroupInvite
{
    /// <summary>
    /// What the link carries: random, and the only thing needed to accept.
    /// </summary>
    public required string Code { get; set; }
    public required string FromUserId { get; set; }

    /// <summary>
    /// The group it invites to; null for an invite to follow each other only.
    /// </summary>
    public Guid? GroupId { get; set; }

    /// <summary>
    /// How many more people may accept it: one for a link between two people, the group's free places for a group's.
    /// </summary>
    public int UsesLeft { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

/// <summary>
/// One go at picking the group's next show: members suggest and vote until it closes, and the best-placed suggestion
/// wins. A group has one open at a time.
/// </summary>
public class PickRound
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }

    /// <summary>
    /// Null once whoever opened it has deleted their account.
    /// </summary>
    public string? OpenedByUserId { get; set; }
    public DateTime OpenedAtUtc { get; set; }

    /// <summary>
    /// When it closes by itself, if whoever opened it set a time.
    /// </summary>
    public DateTime? ClosesAtUtc { get; set; }

    /// <summary>
    /// Null while it is open.
    /// </summary>
    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>
    /// The pick; null while open, and for a round that closed with nothing anyone wanted.
    /// </summary>
    public Guid? WinnerShowId { get; set; }
}

public class PickSuggestion
{
    public Guid RoundId { get; set; }
    public Guid ShowId { get; set; }

    /// <summary>
    /// Null once whoever suggested it has deleted their account: the suggestion and the others' votes on it stay.
    /// </summary>
    public string? SuggestedByUserId { get; set; }
    public DateTime SuggestedAtUtc { get; set; }
}

public class PickVote
{
    public Guid RoundId { get; set; }
    public Guid ShowId { get; set; }
    public required string UserId { get; set; }

    /// <summary>
    /// 2 yes, 1 maybe, 0 no.
    /// </summary>
    public int Value { get; set; }
    public DateTime VotedAtUtc { get; set; }
}

/// <summary>
/// A member saying they have nothing to suggest this round, so the round needn't wait for a suggestion from them.
/// </summary>
public class PickPass
{
    public Guid RoundId { get; set; }
    public string UserId { get; set; } = "";
    public DateTime PassedAtUtc { get; set; }
}
