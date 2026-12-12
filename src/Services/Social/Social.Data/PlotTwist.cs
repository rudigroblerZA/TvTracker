namespace Social.Data;

/// <summary>
/// How a prediction question is answered.
/// </summary>
public enum PredictionKind
{
    YesNo = 0,
    PickOne = 1,
    Number = 2
}

/// <summary>
/// Plot twist: a group's bets on one episode, usually a finale. A group has one league an episode. It locks when the
/// episode first airs, which is read from the episode's copy and not kept here, so a moved air date moves the lock.
/// </summary>
public class PredictionLeague
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public Guid ShowId { get; set; }
    public Guid EpisodeId { get; set; }

    /// <summary>
    /// Null once whoever opened it has deleted their account.
    /// </summary>
    public string? OpenedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class PredictionQuestion
{
    public Guid Id { get; set; }
    public Guid LeagueId { get; set; }

    /// <summary>
    /// Its place among the league's questions, from 0.
    /// </summary>
    public int Position { get; set; }
    public PredictionKind Kind { get; set; }
    public required string Text { get; set; }

    /// <summary>
    /// What a pick-one question offers; empty for the other kinds.
    /// </summary>
    public List<string> Options { get; set; } = [];

    /// <summary>
    /// What a right answer is worth.
    /// </summary>
    public int Points { get; set; }
}
