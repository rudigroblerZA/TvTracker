using TvTracker.IntegrationEvents;

namespace TvTracker.InsightsEngine;

/// <param name="Similarity">How alike the two DNAs are, 0-1.</param>
/// <param name="SharedTraits">Distinctive traits both shows have, strongest first ("Drops all at once").</param>
/// <param name="OtherGenres">The twin's genres the show doesn't have: what it's about instead.</param>
public record DnaTwin(Guid ShowId, double Similarity, IReadOnlyList<string> SharedTraits, IReadOnlyList<string> OtherGenres);

/// <summary>
/// DNA twins: shows made like one show but about something else. The DNAs are close, the two share at least
/// <see cref="MinSharedTraits"/> traits that set them apart from the typical show, and they're the same kind of show
/// (a drama's twin isn't a reality show). "About something else" means few genres in common and at least one of its
/// own, no shared nanogenre, and neither on the provider's similar-shows list of the other: "Shows like this" covers
/// those.
/// </summary>
public static class DnaTwins
{
    /// <summary>
    /// A twin's DNA is at least this similar: about the closest tenth of pairs.
    /// </summary>
    private const double MinSimilarity = 0.85;

    /// <summary>
    /// Twins share at least this many distinctive traits, so the likeness is in what sets the show apart.
    /// </summary>
    private const int MinSharedTraits = 2;

    /// <summary>
    /// Genre overlap (Jaccard) above this, and it's a show like this one, not a twin about something else.
    /// </summary>
    private const double MaxGenreOverlap = 0.34;

    /// <param name="shows">Every show that has DNA; the others can't be twins.</param>
    /// <returns>The twins, closest first, the more popular first among equals; none when the show has no DNA.</returns>
    public static List<DnaTwin> Of(ShowCopy target, IEnumerable<ShowCopy> shows, ShowExtras extras, int limit)
    {
        if (!extras.Dna.TryGetValue(target.ShowId, out var targetDna))
        {
            return [];
        }
        var targetNanogenres = extras.NanogenresOf(target.ShowId);

        return shows
            .Where(s => s.ShowId != target.ShowId && extras.Dna.ContainsKey(s.ShowId) && ShowMatching.KindOf(s) == ShowMatching.KindOf(target))
            .Where(s => ShowMatching.Jaccard(s.Genres, target.Genres) <= MaxGenreOverlap
                && s.Genres.Except(target.Genres, StringComparer.OrdinalIgnoreCase).Any()
                && !target.SimilarShowIds.Contains(s.ShowId) && !s.SimilarShowIds.Contains(target.ShowId)
                && !extras.NanogenresOf(s.ShowId).Intersect(targetNanogenres).Any())
            .Select(s => (Show: s, Similarity: DnaTraits.Similarity(targetDna, extras.Dna[s.ShowId]), Shared: ShowMatching.SharedTraits(targetDna, extras.Dna[s.ShowId])))
            .Where(c => c.Similarity >= MinSimilarity && c.Shared.Count >= MinSharedTraits)
            .OrderByDescending(c => c.Similarity)
            .ThenByDescending(c => c.Show.Popularity)
            .Take(limit)
            .Select(c => new DnaTwin(c.Show.ShowId, Math.Round(c.Similarity!.Value, 3), c.Shared,
                c.Show.Genres.Except(target.Genres, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }
}
