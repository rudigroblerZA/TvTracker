namespace TvTracker.InsightsEngine;

/// <summary>
/// A show picked for a show page or a member, with why.
/// </summary>
public record ScoredShow(Guid ShowId, double Score, string Reason);

/// <summary>
/// "Shows like this": the shows that best match one show (<see cref="ShowMatching"/>), each with the plainest reason
/// there is: a nanogenre both are in, then a close DNA, then what the provider or the genres say.
/// </summary>
public static class SimilarShows
{
    /// <param name="candidates">The shows worth comparing: those sharing a genre, and the provider's similar shows.</param>
    public static List<ScoredShow> Of(ShowCopy target, IEnumerable<ShowCopy> candidates, ShowExtras extras, int limit) =>
        candidates
            .Where(c => c.ShowId != target.ShowId)
            .Select(c => (Show: c, Match: ShowMatching.Match(target, c, extras)))
            .Select(x => new ScoredShow(x.Show.ShowId, Math.Round(x.Match.Score, 4),
                x.Match.SharedNanogenre is { } nanogenre ? $"Also {Article(nanogenre)} {nanogenre.ToLowerInvariant()}"
                : x.Match.DnaLed ? $"Same DNA: {x.Match.SharedTraits}"
                : ReasonFor(target, x.Show)))
            .Where(s => s.Score > 0)
            .OrderByDescending(s => s.Score)
            .Take(limit)
            .ToList();

    public static string ReasonFor(ShowCopy target, ShowCopy candidate)
    {
        if (target.SimilarShowIds.Contains(candidate.ShowId))
        {
            return $"Often watched with {target.Title}";
        }

        var shared = candidate.Genres.Intersect(target.Genres).ToList();
        return shared.Count > 0 ? $"Also {string.Join(" and ", shared.Take(2)).ToLowerInvariant()}" : "Similar themes";
    }

    /// <summary>
    /// "a sports comedy", "an animated family comedy".
    /// </summary>
    private static string Article(string name) => "aeiouAEIOU".Contains(name[0]) ? "an" : "a";
}
