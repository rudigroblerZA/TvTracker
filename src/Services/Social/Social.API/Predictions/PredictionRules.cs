using Social.Data;

namespace Social.API.Predictions;

/// <summary>
/// The rules of Plot twist, a group's prediction league on one episode: what a question may be, what it is worth,
/// when the league locks and how an answer scores. No database or HTTP: <see cref="Apis.PredictionsApi"/> loads the
/// facts and asks here, and a change to a rule comes with a test in <c>PredictionRulesTests</c>.
/// </summary>
public static class PredictionRules
{
    public const int MaxQuestions = 10;
    public const int MaxTextLength = 200;
    public const int MinOptions = 2;
    public const int MaxOptions = 10;
    public const int MaxOptionLength = 60;

    /// <summary>
    /// How far ahead the episodes offered for a league are looked for: the week or so before a finale is when a
    /// group talks about it.
    /// </summary>
    public static readonly TimeSpan OfferedAhead = TimeSpan.FromDays(30);

    /// <summary>
    /// What one off scores on a number question, where exact scores the question's points.
    /// </summary>
    public const int NearMiss = 8;

    public sealed record Template(PredictionKind Kind, string Text);

    /// <summary>
    /// Starters, so a league takes a minute to set up. None names a show, a character or anything that happens.
    /// </summary>
    public static readonly IReadOnlyList<Template> Templates =
    [
        new(PredictionKind.YesNo, "Does a main character die?"),
        new(PredictionKind.YesNo, "Does it end on a cliffhanger?"),
        new(PredictionKind.YesNo, "Is there a time jump?"),
        new(PredictionKind.YesNo, "Does someone we thought was gone come back?"),
        new(PredictionKind.YesNo, "Does the last scene set up another season?"),
        new(PredictionKind.YesNo, "Is a big secret revealed to everyone?"),
        new(PredictionKind.PickOne, "Who comes out on top?"),
        new(PredictionKind.PickOne, "Who gets the last line?"),
        new(PredictionKind.Number, "How many main characters die?"),
        new(PredictionKind.Number, "How many minutes long is it?"),
    ];

    /// <summary>
    /// A kind as a request names it ("yes-no", "pick-one", "number"); null for anything else.
    /// </summary>
    public static PredictionKind? Kind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "yes-no" => PredictionKind.YesNo,
        "pick-one" => PredictionKind.PickOne,
        "number" => PredictionKind.Number,
        _ => null
    };

    public static string Name(PredictionKind kind) => kind switch
    {
        PredictionKind.YesNo => "yes-no",
        PredictionKind.PickOne => "pick-one",
        _ => "number"
    };

    /// <summary>
    /// What a right answer is worth: picking one of several is harder than yes or no, and so is an exact number.
    /// </summary>
    public static int Points(PredictionKind kind) => kind == PredictionKind.YesNo ? 10 : 15;

    /// <summary>
    /// A pick-one question's options as they are kept: trimmed, without blanks or repeats (whatever the case), in
    /// the order given. The other kinds have none.
    /// </summary>
    public static List<string> Options(PredictionKind kind, IEnumerable<string?>? options) =>
        kind != PredictionKind.PickOne || options is null
            ? []
            : options.Select(o => o?.Trim() ?? "").Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// What is wrong with a question, in words for whoever wrote it; null when nothing is.
    /// </summary>
    /// <param name="options">As <see cref="Options"/> gave them.</param>
    public static string? Problem(string? text, PredictionKind kind, IReadOnlyCollection<string> options)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > MaxTextLength)
        {
            return $"A question needs some words, up to {MaxTextLength} characters.";
        }
        if (kind == PredictionKind.PickOne && (options.Count < MinOptions || options.Count > MaxOptions || options.Any(o => o.Length > MaxOptionLength)))
        {
            return $"A pick-one question needs {MinOptions} to {MaxOptions} different options, each up to {MaxOptionLength} characters.";
        }
        return null;
    }

    /// <summary>
    /// Whether a league can be opened on an episode: it has a time to lock at, which hasn't come.
    /// </summary>
    public static bool CanOpen(DateTimeOffset? airsAtUtc, DateTimeOffset nowUtc) => airsAtUtc is { } airs && airs > nowUtc;

    /// <summary>
    /// Whether predictions and questions are closed to change: the episode has started airing somewhere. An episode
    /// that lost its air date isn't locked, and locks when it gets one that has come.
    /// </summary>
    public static bool IsLocked(DateTimeOffset? airsAtUtc, DateTimeOffset nowUtc) => airsAtUtc is { } airs && airs <= nowUtc;

    /// <summary>
    /// What a prediction scores against the settled answer. Yes-or-no and pick-one are right or wrong, whatever the
    /// case; a number scores in full when exact and <see cref="NearMiss"/> when one off. A prediction that isn't a
    /// number, on a number question, scores nothing.
    /// </summary>
    public static int Score(PredictionKind kind, int points, string? answer, string? prediction)
    {
        if (string.IsNullOrWhiteSpace(answer) || string.IsNullOrWhiteSpace(prediction))
        {
            return 0;
        }
        if (kind != PredictionKind.Number)
        {
            return string.Equals(answer.Trim(), prediction.Trim(), StringComparison.OrdinalIgnoreCase) ? points : 0;
        }
        if (!int.TryParse(answer, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var right)
            || !int.TryParse(prediction, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var guess))
        {
            return 0;
        }
        return Math.Abs((long)right - guess) switch
        {
            0 => points,
            1 => Math.Min(NearMiss, points),
            _ => 0
        };
    }

    /// <summary>
    /// The last episode of each season among these: what a league is usually about. A season the provider is still
    /// listing has a "last" episode that isn't its finale yet; it stops being offered when a later one appears.
    /// </summary>
    public static IEnumerable<T> Finales<T>(IEnumerable<T> episodes, Func<T, Guid> show, Func<T, int> season, Func<T, int> number) =>
        episodes.GroupBy(e => (show(e), season(e))).Select(g => g.MaxBy(number)!);
}
