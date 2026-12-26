namespace TvTracker.InsightsEngine;

/// <summary>
/// One member's relationship with one show: whether they follow it, how many of its episodes they watched, and the
/// stars they gave it, if any.
/// </summary>
public sealed record ShowSignal(Guid ShowId, bool Followed, int EpisodesWatched, int? Rating);

/// <summary>
/// A member's picks ("For you"): shows they neither follow, watch, rated nor dismissed, scored against their taste.
/// <list type="bullet">
/// <item><b>Taste:</b> the genres and keywords of their shows, each weighted by how much they engage with it
/// (<see cref="Weight"/>).</item>
/// <item><b>Closest of their shows:</b> the best <see cref="ShowMatching.Match"/> with one of their own, which also
/// makes the reason ("Because you watch X").</item>
/// <item><b>Co-follows:</b> how many people who follow one of their shows follow the candidate.</item>
/// <item><b>Popularity</b>, a little. With nothing known about the member, it is all there is.</item>
/// <item><b>Standing</b> scales the lot (<see cref="Standing"/>): of two shows as much to their taste, the well-rated
/// and well-known one comes first.</item>
/// </list>
/// </summary>
public static class ForYou
{
    /// <summary>
    /// Goes up by one with a change to these rules, or to <see cref="ShowMatching"/>'s, that members should see at once:
    /// every list worked out by an older version is then worked out again. Without that, a list stays as it is until
    /// something it goes by changes.
    /// </summary>
    public const int RulesVersion = 1;

    /// <summary>
    /// How much of the score a show's standing decides: one with none keeps the rest of it. Enough to put a show
    /// nobody has rated behind the well-liked ones like it, and too little to bring up one the member has no taste for.
    /// </summary>
    private const double StandingShare = 0.2;

    /// <summary>
    /// The provider's rating (0-10) that counts for nothing, and the one that counts in full.
    /// </summary>
    private const double PoorRating = 5, GreatRating = 8.5;

    /// <summary>
    /// What a show without a rating is taken to have: TVmaze gives none until enough people have voted, so it is
    /// little known (or not out yet), which is short of being disliked.
    /// </summary>
    private const double UnknownRating = 5.5;

    /// <param name="signals">The member's shows.</param>
    /// <param name="shows">Every show in the catalog.</param>
    /// <param name="coFollows">For a show, how many other followers of the member's shows follow it.</param>
    public static List<ScoredShow> Pick(
        IReadOnlyCollection<ShowSignal> signals, IReadOnlyCollection<ShowCopy> shows, IReadOnlySet<Guid> dismissed,
        IReadOnlyDictionary<Guid, int> coFollows, ShowExtras extras, int limit)
    {
        var engaged = Engaged(signals);
        var showsById = shows.ToDictionary(s => s.ShowId);
        var rated = signals.Where(s => s.Rating is not null).Select(s => s.ShowId).ToHashSet();
        var candidates = shows.Where(s => !engaged.Contains(s.ShowId) && !rated.Contains(s.ShowId) && !dismissed.Contains(s.ShowId)).ToList();

        if (signals.Count == 0)
        {
            // Cold start: what's popular.
            return candidates
                .Select(s => new ScoredShow(s.ShowId, Math.Round(Scaled(s.Popularity / 100, s), 4), "Popular right now"))
                .OrderByDescending(s => s.Score)
                .Take(limit)
                .ToList();
        }

        // Taste profile: how much the member likes each genre and keyword, weighted by engagement.
        var genreWeights = new Dictionary<string, double>();
        var keywordWeights = new Dictionary<string, double>();
        var anchors = new List<(ShowCopy Show, double Weight)>();

        foreach (var signal in signals)
        {
            if (!showsById.TryGetValue(signal.ShowId, out var show))
            {
                continue;
            }

            var weight = Weight(signal);
            if (weight <= 0)
            {
                continue;
            }

            anchors.Add((show, weight));
            foreach (var g in show.Genres)
            {
                genreWeights[g] = genreWeights.GetValueOrDefault(g) + weight;
            }
            foreach (var k in show.Keywords)
            {
                keywordWeights[k] = keywordWeights.GetValueOrDefault(k) + weight;
            }
        }

        var maxGenre = genreWeights.Values.DefaultIfEmpty(1).Max();
        var maxKeyword = keywordWeights.Values.DefaultIfEmpty(1).Max();
        var maxCoFollow = candidates.Select(c => coFollows.GetValueOrDefault(c.ShowId)).DefaultIfEmpty(0).Max();

        var scored = new List<ScoredShow>();
        foreach (var candidate in candidates)
        {
            // Over one more than its genres, so a show said to be "Drama" and nothing else, which says little, doesn't
            // beat one with that and two more the member likes nearly as much.
            var genreScore = candidate.Genres.Sum(g => genreWeights.GetValueOrDefault(g)) / (maxGenre * (candidate.Genres.Count + 1));
            var keywordScore = candidate.Keywords.Count == 0 ? 0 : candidate.Keywords.Sum(k => keywordWeights.GetValueOrDefault(k)) / (maxKeyword * candidate.Keywords.Count);
            var coFollowScore = maxCoFollow == 0 ? 0 : (double)coFollows.GetValueOrDefault(candidate.ShowId) / maxCoFollow;

            // The member's show this candidate is most like, for the "Because you watch X" reason.
            var best = anchors
                .Select(a => (a.Show, Match: ShowMatching.Match(a.Show, candidate, extras), a.Weight))
                .Select(a => (a.Show, a.Match, Score: a.Match.Score * a.Weight))
                .OrderByDescending(a => a.Score)
                .FirstOrDefault();

            var score = Scaled(0.3 * genreScore + 0.15 * keywordScore + 0.2 * coFollowScore
                + 0.3 * Math.Min(1, best.Score) + 0.05 * candidate.Popularity / 100, candidate);

            if (score <= 0)
            {
                continue;
            }

            var reason = best.Show is not null && best.Score > 0.2
                ? best.Match.SharedNanogenre is { } nanogenre ? $"Another {nanogenre.ToLowerInvariant()}, like {best.Show.Title}"
                    : best.Match.DnaLed ? $"Same DNA as {best.Show.Title}: {best.Match.SharedTraits}"
                    : $"Because you watch {best.Show.Title}"
                : coFollowScore > 0.5
                    ? "Popular with people who watch what you watch"
                    // A genre the member's own shows have, never just the candidate's first.
                    : candidate.Genres.Where(g => genreWeights.GetValueOrDefault(g) > 0).OrderByDescending(g => genreWeights[g])
                        .Select(g => $"Because you like {g}").FirstOrDefault()
                      ?? "Recommended for you";

            scored.Add(new ScoredShow(candidate.ShowId, Math.Round(score, 4), reason));
        }

        return scored.OrderByDescending(s => s.Score).Take(limit).ToList();
    }

    /// <summary>
    /// How a show is thought of, whoever is asking (0-1): mostly the provider's rating, and how popular it is.
    /// </summary>
    public static double Standing(ShowCopy show) =>
        0.7 * Math.Clamp(((show.ExternalRating ?? UnknownRating) - PoorRating) / (GreatRating - PoorRating), 0, 1)
        + 0.3 * Math.Clamp(show.Popularity / 100, 0, 1);

    private static double Scaled(double score, ShowCopy show) => score * (1 - StandingShare + StandingShare * Standing(show));

    /// <summary>
    /// The shows the member already has: followed, or with an episode watched. They are never picked, and they are
    /// what "people who watch what you watch" goes by.
    /// </summary>
    public static HashSet<Guid> Engaged(IEnumerable<ShowSignal> signals) =>
        signals.Where(s => s.Followed || s.EpisodesWatched > 0).Select(s => s.ShowId).ToHashSet();

    /// <summary>
    /// How much a show says about the member's taste: one for following it, up to two more for episodes watched, and
    /// the rating scales it (5 stars doubles it; 2 or fewer makes it nothing, so the show is left out of their taste).
    /// </summary>
    public static double Weight(ShowSignal s)
    {
        var weight = (s.Followed ? 1.0 : 0) + Math.Min(s.EpisodesWatched, 20) / 10.0;
        if (s.Rating is { } rating)
        {
            weight *= (rating - 2) / 1.5;
        }
        return weight;
    }
}
