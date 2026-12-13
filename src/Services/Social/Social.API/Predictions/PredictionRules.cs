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

    public const string Yes = "yes", No = "no";

    /// <summary>
    /// The most a number answer can be: enough for minutes, deaths and episodes alike.
    /// </summary>
    public const int MaxNumber = 9999;

    /// <summary>
    /// An answer as it is kept, whether a player's prediction or what someone who watched says happened: "yes" or
    /// "no", the option as the question spells it, or a whole number from 0 without leading zeros. Null for anything
    /// that isn't an answer to this kind of question.
    /// </summary>
    public static string? Answer(PredictionKind kind, IReadOnlyCollection<string> options, string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        return kind switch
        {
            PredictionKind.YesNo => value.ToLowerInvariant() is Yes or No ? value.ToLowerInvariant() : null,
            PredictionKind.PickOne => options.FirstOrDefault(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase)),
            _ => int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number <= MaxNumber
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null
        };
    }

    /// <summary>
    /// How long an answer someone proposed waits for the others who have watched before it is final anyway.
    /// </summary>
    public static readonly TimeSpan SettleWait = TimeSpan.FromHours(24);

    /// <param name="Answer">Null when the players who had watched were split: the question scores nobody.</param>
    public sealed record Settlement(string? Answer);

    /// <summary>
    /// Whether a question's answer is final, and what it is; null while it is still open.
    /// <list type="bullet">
    /// <item><b>At once</b> when at least two players say the same and they are more than half of the players who have
    /// watched: nobody settles a question alone before the others have had a look.</item>
    /// <item><b>After <see cref="SettleWait"/></b> from the first say: the answer most of them gave, which with no
    /// dispute is the one proposed. A tie for most leaves the question without an answer.</item>
    /// </list>
    /// </summary>
    /// <param name="votes">What each player who has watched says the answer was, as <see cref="Answer"/> keeps them.</param>
    /// <param name="watched">How many of the league's players have watched the episode.</param>
    public static Settlement? Settle(IReadOnlyCollection<string> votes, int watched, DateTime? proposedAtUtc, DateTime nowUtc)
    {
        if (votes.Count == 0 || proposedAtUtc is not { } proposed)
        {
            return null;
        }
        var counts = votes.GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Select(g => (Answer: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList();
        var tied = counts.Count > 1 && counts[1].Count == counts[0].Count;
        if (!tied && counts[0].Count >= 2 && counts[0].Count * 2 > Math.Max(watched, votes.Count))
        {
            return new Settlement(counts[0].Answer);
        }
        return nowUtc - proposed >= SettleWait ? new Settlement(tied ? null : counts[0].Answer) : null;
    }

    /// <summary>
    /// How long before the lock the members who haven't answered everything are reminded.
    /// </summary>
    public static readonly TimeSpan RemindedAhead = TimeSpan.FromHours(24);

    /// <summary>
    /// Whether it is time to remind a league's members that it locks: within <see cref="RemindedAhead"/> of an air
    /// time that hasn't come.
    /// </summary>
    public static bool LocksSoon(DateTimeOffset? airsAtUtc, DateTimeOffset nowUtc) => airsAtUtc is { } airs && airs > nowUtc && airs - nowUtc <= RemindedAhead;

    /// <summary>
    /// Whether that reminder says anything new: not for a league opened so close to its lock that the members were
    /// only just told of it.
    /// </summary>
    public static bool WorthReminding(DateTime createdAtUtc, DateTimeOffset airsAtUtc) => airsAtUtc.UtcDateTime - createdAtUtc > RemindedAhead;

    public const string Open = "open", Locked = "locked", Settling = "settling", Scored = "scored";

    /// <summary>
    /// Where a league is: open until its episode airs, then locked; settling once someone who watched has said an
    /// answer; scored when every question is final.
    /// </summary>
    public static string State(bool locked, int questions, int proposed, int settled) =>
        !locked ? Open
        : questions > 0 && settled == questions ? Scored
        : proposed > 0 ? Settling
        : Locked;

    /// <summary>
    /// Whether a league can be opened on an episode: it has a time to lock at, which hasn't come.
    /// </summary>
    public static bool CanOpen(DateTimeOffset? airsAtUtc, DateTimeOffset nowUtc) => airsAtUtc is { } airs && airs > nowUtc;

    /// <summary>
    /// Whether predictions and questions are closed to change: the episode has started airing somewhere, or someone
    /// has already said what happened in it. An episode that lost its air date isn't locked, and locks when it gets
    /// one that has come; but once an answer has been said the league stays shut whatever the air time becomes, since
    /// answers have been shown by then and may be known.
    /// </summary>
    /// <param name="answerSaid">Whether any of the league's questions has an answer proposed or settled.</param>
    public static bool IsLocked(DateTimeOffset? airsAtUtc, DateTimeOffset nowUtc, bool answerSaid = false) =>
        answerSaid || (airsAtUtc is { } airs && airs <= nowUtc);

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
