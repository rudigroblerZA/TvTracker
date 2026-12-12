namespace TvTracker.UI.Models;

/// <param name="Kind">"yes-no", "pick-one" or "number".</param>
/// <param name="Options">What a pick-one question offers; empty for the other kinds.</param>
public record LeagueQuestion(Guid Id, string Kind, string Text, IReadOnlyList<string> Options, int Points);

/// <summary>
/// A group's Plot twist league on one episode, as its group lists it (see Social.API's PredictionsApi).
/// </summary>
/// <param name="LocksAtUtc">When the episode first airs; null while it has no air time.</param>
public record LeagueSummary(Guid Id, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode, DateTime? LocksAtUtc, bool Locked, int Questions);

public record League(Guid Id, Guid GroupId, string GroupName, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode,
    DateTime? LocksAtUtc, bool Locked, IReadOnlyList<LeagueQuestion> Questions);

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
