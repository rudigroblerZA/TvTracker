namespace Social.API.Picks;

/// <summary>
/// The rules of a group's pick round: what a vote is worth, how suggestions are ranked, which one wins, when a round
/// is over, and which shows are offered as ideas. No database or HTTP: <see cref="Apis.GroupsApi"/> loads the facts
/// and asks here, and a change to a rule comes with a test in <c>PickRulesTests</c>.
/// </summary>
public static class PickRules
{
    public const int MaxMembers = 10;
    public const int MaxGroupsEach = 20;
    public const int MaxSuggestionsEach = 3;

    /// <summary>
    /// A round is a choice between people: one member alone has nobody to pick with.
    /// </summary>
    public const int MinMembersToPick = 2;
    public const int MaxIdeas = 8;

    /// <summary>
    /// A show is an idea once this many members have it on their list.
    /// </summary>
    public const int IdeaListedBy = 2;

    public const int Yes = 2, Maybe = 1, No = 0;

    /// <summary>
    /// A vote as a request names it ("yes", "maybe", "no"); null for anything else.
    /// </summary>
    public static int? Value(string? vote) => vote?.Trim().ToLowerInvariant() switch
    {
        "yes" => Yes,
        "maybe" => Maybe,
        "no" => No,
        _ => null
    };

    public static string Name(int value) => value switch { Yes => "yes", Maybe => "maybe", _ => "no" };

    /// <param name="ListedBy">How many members already have the show on their list.</param>
    public sealed record Candidate(Guid ShowId, int Yes, int Maybe, int No, int ListedBy, DateTime SuggestedAtUtc)
    {
        /// <summary>
        /// A yes counts double a maybe; a no takes nothing away, and only settles ties.
        /// </summary>
        public int Points => (2 * Yes) + Maybe;
    }

    /// <summary>
    /// Best first: most points, then fewest against, then the one more members already meant to watch, then the one
    /// suggested first.
    /// </summary>
    public static List<Candidate> Rank(IEnumerable<Candidate> candidates) => candidates
        .OrderByDescending(c => c.Points)
        .ThenBy(c => c.No)
        .ThenByDescending(c => c.ListedBy)
        .ThenBy(c => c.SuggestedAtUtc)
        .ThenBy(c => c.ShowId)
        .ToList();

    /// <summary>
    /// The top of the ranking, unless nobody said yes or maybe to it: a round can end with no pick.
    /// </summary>
    public static Guid? Winner(IReadOnlyList<Candidate> ranked) => ranked.Count > 0 && ranked[0].Points > 0 ? ranked[0].ShowId : null;

    /// <summary>
    /// How many members have voted on every suggestion so far.
    /// </summary>
    public static int VotedOnEverything(IReadOnlyCollection<string> members, IReadOnlyCollection<Guid> suggestions, IEnumerable<(string UserId, Guid ShowId)> votes) =>
        suggestions.Count == 0
            ? 0
            : votes.Where(v => members.Contains(v.UserId) && suggestions.Contains(v.ShowId)).Distinct().GroupBy(v => v.UserId).Count(g => g.Count() == suggestions.Count);

    /// <summary>
    /// Whether the round ends without waiting for its time: every member has suggested a show or said they have
    /// none to suggest, and every member has voted on every suggestion. Votes alone aren't enough: the first to
    /// suggest has voted on everything there is, so the next member's vote would end the round before they had
    /// suggested anything themselves. When everyone passed there is nothing to vote on, and the round ends with no
    /// pick.
    /// </summary>
    /// <param name="suggesters">Who suggested something this round, or passed.</param>
    public static bool Settled(IReadOnlyCollection<string> members, IReadOnlyCollection<Guid> suggestions, IReadOnlyCollection<string> suggesters,
        IEnumerable<(string UserId, Guid ShowId)> votes) =>
        members.Count >= MinMembersToPick && members.All(suggesters.Contains)
        && (suggestions.Count == 0 || VotedOnEverything(members, suggestions, votes) == members.Count);

    /// <summary>
    /// Whether a round's own closing time has come.
    /// </summary>
    public static bool Due(DateTime? closesAtUtc, DateTime nowUtc) => closesAtUtc is { } at && at <= nowUtc;

    /// <summary>
    /// Shows to start from: on several members' lists, started by none of them and not suggested yet; the ones most
    /// members listed first.
    /// </summary>
    public static List<(Guid ShowId, int ListedBy)> Ideas(IEnumerable<(string UserId, Guid ShowId)> listed, IReadOnlySet<Guid> started, IReadOnlySet<Guid> suggested) =>
        listed.Distinct()
            .GroupBy(l => l.ShowId)
            .Select(g => (ShowId: g.Key, ListedBy: g.Count()))
            .Where(i => i.ListedBy >= IdeaListedBy && !started.Contains(i.ShowId) && !suggested.Contains(i.ShowId))
            .OrderByDescending(i => i.ListedBy)
            .ThenBy(i => i.ShowId)
            .Take(MaxIdeas)
            .ToList();
}
