namespace TvTracker.UI.Models;

/// <summary>
/// What a player answered, shown once the league has locked.
/// </summary>
public record LeaguePick(string UserId, string Name, string Value);

public record AnswerTally(string Value, int Votes);

/// <summary>
/// How a question's answer stands, for a player who may see how the episode went.
/// </summary>
/// <param name="Answer">The final answer; null while unsettled, and when it was settled without one.</param>
/// <param name="SettlesAtUtc">When what has been said becomes final if nothing changes.</param>
/// <param name="MyVote">What the member said the answer was.</param>
public record QuestionResult(bool Settled, string? Answer, DateTime? SettlesAtUtc, string? MyVote, IReadOnlyList<AnswerTally> Votes);

/// <param name="Kind">"yes-no", "pick-one" or "number".</param>
/// <param name="Options">What a pick-one question offers; empty for the other kinds.</param>
/// <param name="Mine">The member's own answer.</param>
/// <param name="Picks">Every player's answer; empty until the league locks.</param>
/// <param name="Result">Null unless the member may see how the episode went.</param>
public record LeagueQuestion(Guid Id, string Kind, string Text, IReadOnlyList<string> Options, int Points,
    string? Mine = null, IReadOnlyList<LeaguePick>? Picks = null, QuestionResult? Result = null);

/// <param name="Points">Null unless the member may see how the episode went.</param>
public record LeaguePlayer(string UserId, string Name, int Answered, int? Points = null);

/// <summary>
/// A group's Plot twist league on one episode, as its group lists it (see Social.API's PredictionsApi).
/// </summary>
/// <param name="LocksAtUtc">When the episode first airs; null while it has no air time.</param>
/// <param name="State">"open", "locked", "settling" or "scored".</param>
public record LeagueSummary(Guid Id, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode, DateTime? LocksAtUtc, bool Locked, int Questions,
    string State = League.Open, bool Playing = false);

/// <param name="Playing">Whether the member plays: only players get the questions.</param>
/// <param name="Watched">Whether the member's history has the episode, which lets them say what happened.</param>
/// <param name="ResultsShown">Whether this holds how the episode went: what was said, final answers and scores.</param>
public record League(Guid Id, Guid GroupId, string GroupName, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode,
    DateTime? LocksAtUtc, bool Locked, IReadOnlyList<LeagueQuestion> Questions, string State = League.Open, bool Playing = false, bool Watched = false,
    bool ResultsShown = false, int QuestionCount = 0, IReadOnlyList<LeaguePlayer>? Players = null)
{
    public const string Open = "open", LockedState = "locked", Settling = "settling", Scored = "scored";
}

/// <summary>
/// An episode a league can be opened on.
/// </summary>
public record LeagueEpisode(Guid EpisodeId, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode, DateTime AirsAtUtc);

public record QuestionTemplate(string Kind, string Text);

public record LeagueOffers(IReadOnlyList<LeagueEpisode> Episodes, IReadOnlyList<QuestionTemplate> Templates, int MaxQuestions);

/// <summary>
/// A question while it is being written.
/// </summary>
public sealed class QuestionDraft
{
    public const string YesNo = "yes-no", PickOne = "pick-one", Number = "number";

    public string Kind { get; set; } = YesNo;
    public string Text { get; set; } = "";

    /// <summary>
    /// A pick-one question's options, one a line.
    /// </summary>
    public string Options { get; set; } = "";

    public static QuestionDraft Of(LeagueQuestion question) => new() { Kind = question.Kind, Text = question.Text, Options = string.Join("\n", question.Options) };

    /// <summary>
    /// The question as the service takes it.
    /// </summary>
    public object ToRequest() => new
    {
        kind = Kind,
        text = Text,
        options = Kind == PickOne ? Options.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : []
    };
}
