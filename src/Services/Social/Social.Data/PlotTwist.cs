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
/// Whether it is open, locked, being settled or scored is likewise worked out, from that time and its questions.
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

    /// <summary>
    /// When the members were told it locks within a day, which they are once; null until then.
    /// </summary>
    public DateTime? LocksSoonToldAtUtc { get; set; }

    /// <summary>
    /// When the players were told the results are in, which they are once; null until every answer is final.
    /// </summary>
    public DateTime? ResultsToldAtUtc { get; set; }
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

    /// <summary>
    /// When a player who had watched first said what the answer was: the day's wait before it is final counts from
    /// here. Null until someone has.
    /// </summary>
    public DateTime? ProposedAtUtc { get; set; }

    /// <summary>
    /// The answer, once settled. Null while it isn't, and for a question settled without one (the players who had
    /// watched were split), which scores nobody.
    /// </summary>
    public string? Answer { get; set; }

    /// <summary>
    /// When its answer became final; nothing about it changes after.
    /// </summary>
    public DateTime? SettledAtUtc { get; set; }
}

/// <summary>
/// A group member who plays a league. Only players are shown its questions, which can themselves give away what
/// happened earlier in the show.
/// </summary>
public class PredictionPlayer
{
    public Guid LeagueId { get; set; }
    public required string UserId { get; set; }
    public DateTime JoinedAtUtc { get; set; }
}

/// <summary>
/// A player's answer to a question, theirs to change until the league locks.
/// </summary>
public class Prediction
{
    public Guid QuestionId { get; set; }
    public required string UserId { get; set; }
    public Guid LeagueId { get; set; }

    /// <summary>
    /// "yes" or "no", one of the question's options, or a whole number, as <c>PredictionRules.Answer</c> keeps them.
    /// </summary>
    public required string Value { get; set; }
    public DateTime MadeAtUtc { get; set; }
}

/// <summary>
/// What a player who has watched the episode says a question's answer was.
/// </summary>
public class AnswerVote
{
    public Guid QuestionId { get; set; }
    public required string UserId { get; set; }
    public Guid LeagueId { get; set; }
    public required string Value { get; set; }
    public DateTime VotedAtUtc { get; set; }
}
