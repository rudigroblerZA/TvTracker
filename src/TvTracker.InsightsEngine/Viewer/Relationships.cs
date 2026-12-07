namespace TvTracker.InsightsEngine;

/// <param name="Enough">At least <see cref="Relationships.MinShows"/> shows to read a status from; otherwise only the groups.</param>
/// <param name="Shows">Shows with a status: everything started or followed.</param>
/// <param name="Status">The viewer's own relationship status with TV; null when there isn't enough.</param>
/// <param name="GhostRate">Started shows that ended up ghosted or love-bombed, 0-1; null under <see cref="Relationships.MinStarted"/> started.</param>
/// <param name="Groups">The statuses that have shows, in a fixed order, the going concerns first.</param>
public record RelationshipsDto(bool Enough, int Shows, RelationshipStatusDto? Status, double? GhostRate, LongestRelationshipDto? Longest,
    IReadOnlyList<RelationshipGroupDto> Groups);

/// <param name="Key">"open", "taken", "complicated", "talking" or "single".</param>
public record RelationshipStatusDto(string Key, string Name, string Line);

/// <param name="Key">"steady", "committed", "situationship", "talking", "soft-launch", "break", "love-bombed", "ghosted", "toxic",
/// "got-away" or "ex".</param>
/// <param name="Count">Every show with the status; <paramref name="Shows"/> lists the most recent of them.</param>
public record RelationshipGroupDto(string Key, string Name, string Meaning, int Count, IReadOnlyList<RelationshipShowDto> Shows);

/// <param name="Line">Why the show has its status, in numbers only: no episode is named.</param>
public record RelationshipShowDto(Guid ShowId, string Title, string? PosterUrl, string Line, int Watched, int Aired);

/// <param name="Days">From the first episode marked to the last.</param>
public record LongestRelationshipDto(Guid ShowId, string Title, string? PosterUrl, int Days);

/// <summary>
/// What is known of the viewer and one show.
/// </summary>
/// <param name="Aired">Regular episodes aired.</param>
/// <param name="Watched">Of those, the ones watched.</param>
/// <param name="Marks">When each watch of a regular aired episode was marked, oldest first.</param>
/// <param name="Timed">The marks that say when something was watched: those not made in bulk, oldest first.</param>
public sealed record ShowHistory(Guid ShowId, string Title, string? PosterUrl, bool Ended, int Aired, int Watched, DateTime? FollowedAtUtc,
    int? Stars, IReadOnlyList<DateTime> Marks, IReadOnlyList<DateTime> Timed);

/// <summary>
/// "It's complicated": the viewer's relationship status with each show they started or follow, in the words people use for
/// their own, computed on request from their own follows, watches and ratings. The first rule that fits gives the status:
/// <list type="bullet">
/// <item><b>Soft launch:</b> followed, nothing watched.</item>
/// <item><b>Toxic:</b> rated <see cref="ToxicStars"/> stars or fewer with <see cref="ToxicEpisodes"/>+ episodes and half the show watched.</item>
/// <item><b>Committed</b> (running), <b>the one that got away</b> (ended, five stars) or <b>exes on good terms</b> (ended):
/// everything aired is watched.</item>
/// <item><b>Love-bombed:</b> <see cref="BurstEpisodes"/>+ episodes in the first <see cref="BurstDays"/> days, most of what was
/// ever watched, then nothing for <see cref="LoveBombQuietDays"/> days.</item>
/// <item><b>Ghosted:</b> episodes left and nothing for <see cref="GhostedDays"/> days.</item>
/// <item><b>Situationship:</b> watched in <see cref="Spells"/>+ spells (a gap of more than <see cref="SpellGapDays"/> days
/// starts a new one) over <see cref="SituationshipDays"/>+ days, and still not finished.</item>
/// <item><b>Talking stage:</b> <see cref="TalkingEpisodes"/> episodes or fewer, the last within <see cref="BreakDays"/> days.</item>
/// <item><b>Going steady:</b> watched in the last <see cref="SteadyDays"/> days. Otherwise <b>on a break</b>.</item>
/// </list>
/// Marks made in bulk (<see cref="ShowFactRules.BulkMark"/>+ of a show at once) count as progress but not as when anything
/// was watched, so they never make a love-bombing or a spell, and never make a show look recently watched: how long
/// it has been quiet goes by the other marks, and by the bulk ones only for a show that has no others. Specials
/// aren't episodes here: a show with only specials watched has nothing watched.
/// </summary>
public static class Relationships
{
    public const int MinShows = 3;

    public const int MinStarted = 5;

    public const int ToxicStars = 2;

    public const int ToxicEpisodes = 8;

    public const int BurstEpisodes = 6;

    public const int BurstDays = 3;

    public const int LoveBombQuietDays = 30;

    public const int GhostedDays = 60;

    public const int Spells = 3;

    public const int SpellGapDays = 14;

    public const int SituationshipDays = 60;

    public const int TalkingEpisodes = 3;

    public const int BreakDays = 30;

    public const int SteadyDays = 14;

    private const int MaxPerGroup = 12;

    private const int LongestFromDays = 30;

    private static readonly (string Key, string Name, string Meaning)[] Statuses =
    [
        ("steady", "Going steady", "You watch it regularly, and there's more to come."),
        ("committed", "Committed", "Caught up, and waiting for it to come back."),
        ("situationship", "Situationship", "On and off for months. Never finished, never over."),
        ("talking", "Talking stage", "A few episodes in. Too early to say."),
        ("soft-launch", "Soft launch", "Followed, and nothing has happened yet."),
        ("break", "On a break", "A few quiet weeks. It could go either way."),
        ("love-bombed", "Love-bombed", "You came on strong, then vanished."),
        ("ghosted", "Ghosted", "You stopped without a word, with episodes left."),
        ("toxic", "Toxic", "You rate it low and keep watching anyway."),
        ("got-away", "The one that got away", "You loved it, and it ended."),
        ("ex", "Exes on good terms", "You saw it through to the end.")
    ];

    private static readonly string[] Messy = ["situationship", "break", "love-bombed", "ghosted", "toxic"];

    /// <summary>
    /// The viewer's statuses, from every show they follow or have a watch on.
    /// </summary>
    public static RelationshipsDto Of(IEnumerable<ShowHistory> shows, DateTime nowUtc)
    {
        var placed = shows.Select(s => (Show: s, Status: Classify(s, nowUtc)))
            .Where(x => x.Status is not null)
            .Select(x => (x.Show, x.Status!.Value.Key, x.Status.Value.Line))
            .ToList();
        var byStatus = placed.ToLookup(p => p.Key);
        var groups = Statuses.Where(s => byStatus.Contains(s.Key))
            .Select(s => new RelationshipGroupDto(s.Key, s.Name, s.Meaning, byStatus[s.Key].Count(),
                byStatus[s.Key].OrderByDescending(p => LastHeardOf(p.Show)).ThenBy(p => p.Show.Title, StringComparer.Ordinal)
                    .Take(MaxPerGroup)
                    .Select(p => new RelationshipShowDto(p.Show.ShowId, p.Show.Title, p.Show.PosterUrl, p.Line, p.Show.Watched, p.Show.Aired))
                    .ToList()))
            .ToList();

        var started = placed.Count(p => p.Key != "soft-launch");
        var left = byStatus["ghosted"].Count() + byStatus["love-bombed"].Count();
        var longest = placed.Where(p => p.Show.Marks.Count > 1)
            .Select(p => (p.Show, Days: (int)(p.Show.Marks[^1] - p.Show.Marks[0]).TotalDays))
            .Where(x => x.Days >= LongestFromDays)
            .OrderByDescending(x => x.Days).ThenBy(x => x.Show.Title, StringComparer.Ordinal)
            .Select(x => new LongestRelationshipDto(x.Show.ShowId, x.Show.Title, x.Show.PosterUrl, x.Days))
            .FirstOrDefault();
        var enough = placed.Count >= MinShows;

        return new RelationshipsDto(enough, placed.Count, enough ? Overall(groups) : null,
            started >= MinStarted ? (double)left / started : null, longest, groups);
    }

    /// <summary>
    /// The show's status and the line that says why; null for a show that is neither followed nor started.
    /// </summary>
    internal static (string Key, string Line)? Classify(ShowHistory show, DateTime nowUtc)
    {
        if (show.Watched == 0 || show.Marks.Count == 0)
        {
            return show.FollowedAtUtc is { } followed
                ? ("soft-launch", $"Followed {Span(Days(nowUtc - followed))} ago. Not one episode watched.")
                : null;
        }

        var when = show.Timed.Count > 0 ? show.Timed : show.Marks;
        var quiet = Days(nowUtc - when[^1]);
        var left = show.Aired - show.Watched;
        if (show.Stars is <= ToxicStars && show.Watched >= ToxicEpisodes && show.Watched * 2 >= show.Aired)
        {
            return ("toxic", $"You gave it {Count(show.Stars.Value, "star")}. You've watched {Count(show.Watched, "episode")}.");
        }
        if (left <= 0)
        {
            var together = Days(nowUtc - show.Marks[0]);
            if (!show.Ended)
            {
                return ("committed", together >= SteadyDays
                    ? $"Caught up on all {Count(show.Watched, "episode")}, {Span(together)} in."
                    : $"Caught up on all {Count(show.Watched, "episode")}.");
            }
            return show.Stars == 5
                ? ("got-away", $"All {Count(show.Watched, "episode")}, five stars, and it's over.")
                : ("ex", quiet >= SteadyDays ? $"All {Count(show.Watched, "episode")}. You finished {Span(quiet)} ago." : $"All {Count(show.Watched, "episode")}, just finished.");
        }

        if (quiet >= LoveBombQuietDays && Burst(show) is { } burst)
        {
            return ("love-bombed", $"{Count(burst.Episodes, "episode")} in {Count(burst.Days, "day")}, then nothing for {Span(quiet)}.");
        }
        if (quiet >= GhostedDays)
        {
            return ("ghosted", $"Nothing for {Span(quiet)}. {Count(left, "episode")} left on read.");
        }
        if (OnAndOff(show) is { } spells)
        {
            return ("situationship", $"On and off for {Span(spells.Days)}: back {spells.Count - 1} times, {show.Watched} of {show.Aired} episodes, never finished.");
        }
        if (show.Watched <= TalkingEpisodes && quiet < BreakDays)
        {
            return ("talking", $"{Count(show.Watched, "episode")} in. Seeing where it goes.");
        }
        if (quiet <= SteadyDays)
        {
            var recent = when.Count(m => m >= nowUtc.AddDays(-28));
            return ("steady", $"{Count(recent, "episode")} in the last four weeks, {left} to go.");
        }
        return ("break", $"Nothing for {Span(quiet)}. {Count(left, "episode")} waiting.");
    }

    // Coming on strong: the opening days hold enough episodes, and most of everything ever marked.
    private static (int Episodes, int Days)? Burst(ShowHistory show)
    {
        if (show.Timed.Count < BurstEpisodes)
        {
            return null;
        }
        var first = show.Timed[0];
        var opening = show.Timed.TakeWhile(t => t < first.AddDays(BurstDays)).ToList();
        return opening.Count >= BurstEpisodes && opening.Count * 10 >= show.Marks.Count * 7
            ? (opening.Count, Math.Max(1, (int)Math.Ceiling((opening[^1] - first).TotalDays)))
            : null;
    }

    private static (int Count, int Days)? OnAndOff(ShowHistory show)
    {
        if (show.Timed.Count < Spells)
        {
            return null;
        }
        var spells = 1 + show.Timed.Zip(show.Timed.Skip(1), (a, b) => b - a).Count(gap => gap.TotalDays > SpellGapDays);
        var days = Days(show.Timed[^1] - show.Timed[0]);
        return spells >= Spells && days >= SituationshipDays ? (spells, days) : null;
    }

    // The viewer's own status: going concerns against the messy ones.
    private static RelationshipStatusDto Overall(List<RelationshipGroupDto> groups)
    {
        int Of(string key) => groups.FirstOrDefault(g => g.Key == key)?.Count ?? 0;
        var going = Of("steady") + Of("committed");
        var messy = Messy.Sum(Of);
        var early = Of("talking") + Of("soft-launch");

        if (messy > going)
        {
            var parts = groups.Where(g => Messy.Contains(g.Key)).Select(g => $"{g.Count} {g.Name.ToLowerInvariant()}");
            return new("complicated", "It's complicated", $"{string.Join(", ", parts)}, against {going} going well.");
        }
        if (going >= 2)
        {
            return new("open", "In an open relationship", $"Seeing {going} shows at once, and keeping up with all of them.");
        }
        if (going == 1)
        {
            var one = groups.First(g => g.Key is "steady" or "committed").Shows[0];
            return new("taken", "In a relationship", $"It's {one.Title}. The rest is history.");
        }
        return early > 0
            ? new("talking", "Single, but talking", $"Nothing serious yet: {Count(early, "show")} in the early days.")
            : new("single", "Single", "Everything you started is finished. Time to meet someone new.");
    }

    private static DateTime LastHeardOf(ShowHistory show) => show.Marks.Count > 0 ? show.Marks[^1] : show.FollowedAtUtc ?? DateTime.MinValue;

    private static int Days(TimeSpan span) => Math.Max(0, (int)span.TotalDays);

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>
    /// A length of time in the largest unit that reads naturally: days up to two weeks, weeks up to two months, months
    /// up to two years, then years.
    /// </summary>
    internal static string Span(int days) => days switch
    {
        < 14 => Count(days, "day"),
        < 60 => Count(days / 7, "week"),
        < 730 => Count(days / 30, "month"),
        _ => Count(days / 365, "year")
    };
}
