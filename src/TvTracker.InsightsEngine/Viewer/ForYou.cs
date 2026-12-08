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
/// </list>
/// </summary>
public static class ForYou
{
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
                .OrderByDescending(s => s.Popularity)
                .Take(limit)
                .Select(s => new ScoredShow(s.ShowId, s.Popularity / 100, "Popular right now"))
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
            var genreScore = candidate.Genres.Count == 0 ? 0 : candidate.Genres.Sum(g => genreWeights.GetValueOrDefault(g)) / (maxGenre * candidate.Genres.Count);
            var keywordScore = candidate.Keywords.Count == 0 ? 0 : candidate.Keywords.Sum(k => keywordWeights.GetValueOrDefault(k)) / (maxKeyword * candidate.Keywords.Count);
            var coFollowScore = maxCoFollow == 0 ? 0 : (double)coFollows.GetValueOrDefault(candidate.ShowId) / maxCoFollow;

            // The member's show this candidate is most like, for the "Because you watch X" reason.
            var best = anchors
                .Select(a => (a.Show, Match: ShowMatching.Match(a.Show, candidate, extras), a.Weight))
                .Select(a => (a.Show, a.Match, Score: a.Match.Score * a.Weight))
                .OrderByDescending(a => a.Score)
                .FirstOrDefault();

            var score = 0.3 * genreScore + 0.15 * keywordScore + 0.2 * coFollowScore
                + 0.3 * Math.Min(1, best.Score) + 0.05 * candidate.Popularity / 100;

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
