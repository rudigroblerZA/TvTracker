using TvTracker.IntegrationEvents;

namespace TvTracker.InsightsEngine;

/// <summary>
/// What sits beside the shows being compared: each show's DNA (trait key to value, 0-1) and its nanogenres from the
/// catalog ("Sports comedy"), most specific first. A show can have neither.
/// </summary>
public sealed record ShowExtras(IReadOnlyDictionary<Guid, Dictionary<string, double>> Dna, IReadOnlyDictionary<Guid, List<string>> Nanogenres)
{
    public static readonly ShowExtras None = new(new Dictionary<Guid, Dictionary<string, double>>(), new Dictionary<Guid, List<string>>());

    public IReadOnlyList<string> NanogenresOf(Guid showId) => Nanogenres.GetValueOrDefault(showId) ?? [];
}

/// <param name="Score">0-1: content similarity, scaled by DNA affinity.</param>
/// <param name="DnaLed">The DNAs are close and share distinctive traits, so they make the better reason.</param>
/// <param name="SharedTraits">Distinctive traits both shows have, strongest first ("drops all at once, big finales").</param>
/// <param name="SharedNanogenre">The most specific nanogenre both shows are in ("Sports comedy"), the plainest reason there is.</param>
public sealed record ShowMatch(double Score, bool DnaLed, string? SharedTraits, string? SharedNanogenre = null);

/// <summary>
/// How alike two shows are, for "shows like this", DNA twins and a member's picks. It blends:
/// <list type="bullet">
/// <item><b>Content:</b> the provider's similar-shows list plus overlap of genres, keywords and cast.</item>
/// <item><b>Nanogenres:</b> sharing one of the catalog's discovered nanogenres ("Sports comedy").</item>
/// <item><b>DNA:</b> how alike two shows are made and play out (<see cref="DnaTraits"/>).</item>
/// </list>
/// </summary>
public static class ShowMatching
{
    /// <summary>
    /// Added to the content score for shared nanogenres (scaled by their overlap): a nanogenre is a whole group of shows
    /// like each other (discovered by the catalog), so sharing one says more than overlapping genres or keywords. A
    /// bonus, not a share of the score: most shows are in no nanogenre, and a share cost every such pair a quarter of
    /// its score, enough to drop it below the "Because you watch" reason.
    /// </summary>
    private const double NanogenreBonus = 0.25;

    /// <summary>
    /// DNA scales the content score between 1 − <see cref="DnaShare"/> (nothing alike) and 1 (alike): it reorders
    /// shows that are already about similar things, and never makes a show about something else similar. Two shows
    /// without DNA to compare get a middling affinity, so they aren't favoured or punished for it.
    /// </summary>
    private const double DnaShare = 0.5;

    private const double UnknownAffinity = 0.5;

    /// <summary>
    /// A reason names the DNA from this affinity, when the shows also share a distinctive trait.
    /// </summary>
    private const double DnaReasonAffinity = 0.6;

    /// <summary>
    /// DNA similarity bunches between 0.6 and 0.95 (most shows share some form), so it's rescaled to an affinity:
    /// <see cref="DnaFloor"/> and below is none, <see cref="DnaCeiling"/> and above full.
    /// </summary>
    private const double DnaFloor = 0.65;
    private const double DnaCeiling = 0.95;

    public static ShowMatch Match(ShowCopy a, ShowCopy b, ShowExtras extras)
    {
        var nanogenresA = extras.NanogenresOf(a.ShowId);
        var nanogenresB = extras.NanogenresOf(b.ShowId);
        var sharedNanogenre = nanogenresA.FirstOrDefault(nanogenresB.Contains);
        var content = Math.Min(1, Similarity(a, b) + NanogenreBonus * Jaccard(nanogenresA, nanogenresB));

        var dna = extras.Dna;
        if (!dna.TryGetValue(a.ShowId, out var dnaA) || !dna.TryGetValue(b.ShowId, out var dnaB)
            || DnaTraits.Similarity(dnaA, dnaB) is not { } similarity)
        {
            return new ShowMatch(content * (1 - DnaShare + DnaShare * UnknownAffinity), false, null, sharedNanogenre);
        }

        // DNA describes form, not subject: a reality show and a drama can be made alike, so a different kind of show
        // (from the catalog's keywords: its type and language) weakens the match a lot, and another language a little.
        var affinity = Math.Clamp((similarity - DnaFloor) / (DnaCeiling - DnaFloor), 0, 1);
        if (KindOf(a) != KindOf(b))
        {
            affinity *= 0.4;
        }
        if (!a.Keywords.Where(k => !ShowKinds.All.Contains(k)).Intersect(b.Keywords.Where(k => !ShowKinds.All.Contains(k))).Any())
        {
            affinity *= 0.8;
        }

        var shared = SharedTraits(dnaA, dnaB).Take(2).Select(t => t.ToLowerInvariant()).ToList();

        return new ShowMatch(content * (1 - DnaShare + DnaShare * affinity),
            affinity >= DnaReasonAffinity && shared.Count > 0,
            shared.Count == 0 ? null : string.Join(", ", shared),
            sharedNanogenre);
    }

    /// <summary>
    /// Labels of the traits both shows have and that set both apart from the typical show ("Drops all at once"), most
    /// distinctive first.
    /// </summary>
    public static List<string> SharedTraits(Dictionary<string, double> a, Dictionary<string, double> b) =>
        DnaTraits.All
            .Where(t => a.ContainsKey(t.Key) && b.ContainsKey(t.Key))
            .Select(t => (Label: DnaTraits.LabelFor(t.Key, a[t.Key]), Other: DnaTraits.LabelFor(t.Key, b[t.Key]),
                Distinctiveness: Math.Min(DnaTraits.Distinctiveness(t.Key, a[t.Key]), DnaTraits.Distinctiveness(t.Key, b[t.Key])),
                t.Weight))
            .Where(t => t.Label == t.Other && t.Distinctiveness > 0)
            .OrderByDescending(t => t.Weight * t.Distinctiveness)
            .Select(t => t.Label!)
            .ToList();

    /// <summary>
    /// The kind of show its keywords say it is (scripted, reality, documentary...); null when they don't say.
    /// </summary>
    public static string? KindOf(ShowCopy show) => ShowKinds.Of(show.Keywords);

    public static double Similarity(ShowCopy a, ShowCopy b)
    {
        var providerRank = a.SimilarShowIds.IndexOf(b.ShowId);
        var providerScore = providerRank < 0 ? 0 : 1.0 - providerRank * 0.1;

        return 0.4 * Math.Max(0, providerScore)
            + 0.3 * Jaccard(a.Genres, b.Genres)
            + 0.2 * Jaccard(a.Keywords, b.Keywords)
            + 0.1 * Jaccard(a.CastNames, b.CastNames);
    }

    public static double Jaccard(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0;
        }

        var setA = a.Select(x => x.ToLowerInvariant()).ToHashSet();
        var setB = b.Select(x => x.ToLowerInvariant()).ToHashSet();
        var intersection = setA.Count(setB.Contains);
        return (double)intersection / (setA.Count + setB.Count - intersection);
    }
}
