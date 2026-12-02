namespace TvTracker.InsightsEngine;

/// <summary>
/// What the discovery lists know about one show.
/// </summary>
/// <param name="Finales">Its best season finales with their list scores; none unless it's <see cref="ShowInsightContext.WellRated"/>.</param>
/// <param name="Followers">How many of our users follow it.</param>
/// <param name="OurRating">Our users' average stars, when enough rated it to show.</param>
/// <param name="RuntimeMinutes">Minutes to watch it all.</param>
public sealed record DiscoveryCandidate(
    ShowCopy Show, int AiredEpisodes, bool WellRated, Consistency? Consistency, int Followers,
    IReadOnlyList<(EpisodeCopy Finale, double Score)> Finales, IReadOnlyList<ShowTag> Tags, double? OurRating, int RuntimeMinutes,
    GetsGoodTurn? Turn, Landing? Landing, WorthIt? WorthIt)
{
    public bool Has(string tag) => Tags.Any(t => t.Key == tag);
}

/// <summary>
/// A show's place in one discovery list.
/// </summary>
/// <param name="List">One of <see cref="DiscoveryLists"/>.</param>
/// <param name="Genre">The genre the list is for; "" for the overall one.</param>
/// <param name="Rank">From 0, best first.</param>
/// <param name="Value">What the list shows beside it: a rating, a spread, minutes, a score (see each list).</param>
/// <param name="EpisodeId">The episode the entry is about (a finale, where it gets good), when it names one.</param>
public sealed record DiscoveryEntry(
    string List, string Genre, int Rank, Guid ShowId, string ShowTitle, string? PosterUrl, double? ShowExternalRating, double Value,
    Guid? EpisodeId, int? SeasonNumber, int? EpisodeNumber, string? EpisodeTitle);

public static partial class DiscoveryLists
{
    public const int ListLength = 30;

    // The list across every genre comes first, under no genre.
    private static readonly string[] AllGenres = [""];

    /// <summary>
    /// Hidden gems: shows rated at least this, outside the catalog's most popular <see cref="HiddenGemPopularShare"/>
    /// on the provider (TVmaze's popularity tops out at 100 for the famous ones), and followed by fewer than the
    /// minimum number of our users.
    /// </summary>
    public const double HiddenGemMinRating = 7.5;

    public const double HiddenGemPopularShare = 0.4;

    /// <summary>
    /// The popularity a hidden gem must be under: that of the least popular show among the catalog's most popular
    /// <see cref="HiddenGemPopularShare"/>. With too few shows for that share to be even one, there is no such show
    /// and nothing is too popular (a catalog of two has gems too).
    /// </summary>
    public static double PopularCutoff(IEnumerable<double> popularities)
    {
        var byPopularity = popularities.OrderDescending().ToList();
        var popular = (int)(byPopularity.Count * HiddenGemPopularShare);
        return popular == 0 ? double.PositiveInfinity : byPopularity[popular - 1];
    }

    /// <summary>
    /// What "a great ending" means wherever shows are named for one (the discovery list, a network's card): it sticks
    /// the landing, with a strong finale and a final season that holds up. A strong finale after a weak last season
    /// isn't one.
    /// </summary>
    public static bool IsGreatEnding(Landing? landing) => landing is { Verdict: LandingVerdicts.Sticks };

    /// <summary>
    /// The consistency lists only rank shows rated at least this, so dull-but-steady shows don't top them.
    /// </summary>
    public const double MostConsistentMinRating = 7.5;

    public const double RollercoasterMinRating = 7.0;

    /// <summary>
    /// Worth the wait: slow starters rated at least this as a show...
    /// </summary>
    public const double WorthTheWaitMinRating = 7.5;

    /// <summary>
    /// ...that rate at least this much better from the turn than before it.
    /// </summary>
    public const double WorthTheWaitMinLift = 0.4;

    /// <summary>
    /// Great endings: ended shows rated at least this that stick the landing.
    /// </summary>
    public const double GreatEndingsMinRating = 7.5;

    /// <summary>
    /// What the lists take from a show and its finished document.
    /// </summary>
    public static DiscoveryCandidate CandidateOf(ShowInsightContext show, ShowInsights insights)
    {
        List<(EpisodeCopy Finale, double Score)> finales = show.WellRated
            ? FinalesOf(show)
                .Select(f => (f, show.ListScore(f)))
                .OrderByDescending(f => f.Item2)
                .Take(TopEpisodeLists.MaxEpisodesPerShow)
                .ToList()
            : [];
        return new DiscoveryCandidate(show.Show, show.Aired.Count, show.WellRated, insights.Patterns?.Consistency,
            show.Sources.FollowersByShow[show.ShowId].Count(), finales, insights.Tags ?? [], insights.Rating.Ours,
            insights.Run.RuntimeMinutes, insights.GetsGood?.Turn, insights.Landing, insights.WorthIt);
    }

    /// <summary>
    /// Each fully aired regular season's finale (the last to air, as the show's own patterns have it), when it's
    /// rated and the season has enough rated episodes.
    /// </summary>
    public static IEnumerable<EpisodeCopy> FinalesOf(ShowInsightContext show) => show.Seasons
        .Where(s => s.Stats.Number > 0 && s.Stats.AiredCount > 0 && s.Stats.AiredCount == s.Stats.EpisodeCount && s.RatingCounts)
        .Select(s => show.FinaleOf(s.Stats.Number)!)
        .Where(e => e.ExternalRating is not null);

    /// <summary>
    /// Every list, overall (genre "") and for each genre a candidate has, each ranked from 0 and cut to
    /// <see cref="ListLength"/>.
    /// </summary>
    public static List<DiscoveryEntry> Ranked(IReadOnlyCollection<DiscoveryCandidate> candidates)
    {
        var genres = AllGenres.Concat(candidates.SelectMany(c => c.Show.Genres).Distinct());
        var entries = new List<DiscoveryEntry>();

        var popularCutoff = PopularCutoff(candidates.Select(c => c.Show.Popularity));

        foreach (var genre in genres)
        {
            var inGenre = candidates.Where(c => genre == "" || c.Show.Genres.Contains(genre)).ToList();

            Add(HiddenGems, genre, inGenre
                .Where(c => c.AiredEpisodes > 0 && c.Show.ExternalRating >= HiddenGemMinRating
                    && c.Show.Popularity < popularCutoff && c.Followers < InsightRules.MinUsersToShow)
                .OrderByDescending(c => c.Show.ExternalRating)
                .ThenBy(c => c.Show.Popularity)
                .Select(c => Entry(c.Show, c.Show.ExternalRating!.Value)));

            Add(MostConsistent, genre, inGenre
                .Where(c => c.WellRated && c.Consistency is not null && c.Show.ExternalRating >= MostConsistentMinRating)
                .OrderBy(c => c.Consistency!.Spread)
                .ThenByDescending(c => c.Show.ExternalRating)
                .Select(c => Entry(c.Show, c.Consistency!.Spread)));

            Add(Rollercoasters, genre, inGenre
                .Where(c => c.WellRated && c.Consistency is not null && c.Show.ExternalRating >= RollercoasterMinRating)
                .OrderByDescending(c => c.Consistency!.Spread)
                // Equal spreads are common (they're rounded): without these the order changed from run to run.
                .ThenByDescending(c => c.Show.ExternalRating)
                .ThenBy(c => c.Show.ShowId)
                .Select(c => Entry(c.Show, c.Consistency!.Spread)));

            Add(BestFinales, genre, inGenre
                .SelectMany(c => c.Finales.Select(f => (c.Show, f.Finale, f.Score)))
                .OrderByDescending(f => f.Score)
                .ThenByDescending(f => f.Show.Popularity)
                .Select(f => Entry(f.Show, f.Finale.ExternalRating!.Value, f.Finale)));

            // Value: minutes to watch it all.
            Add(Bingeable, genre, inGenre
                .Where(c => c.Has(ShowTags.Bingeable))
                .OrderByDescending(c => c.Show.ExternalRating ?? 0)
                .ThenByDescending(c => c.Show.Popularity)
                .Select(c => Entry(c.Show, c.RuntimeMinutes)));

            Add(WeekendBinges, genre, inGenre
                .Where(c => c.Has(ShowTags.WeekendBinge))
                .OrderByDescending(c => c.Show.ExternalRating ?? 0)
                .ThenByDescending(c => c.Show.Popularity)
                .Select(c => Entry(c.Show, c.RuntimeMinutes)));

            // Value: our users' average stars, or 0 when it's a favourite by the provider's rating.
            Add(FanFavorites, genre, inGenre
                .Where(c => c.Has(ShowTags.FanFavorite))
                .OrderByDescending(c => c.OurRating is >= ShowTags.FanFavoriteMinStars)
                .ThenByDescending(c => c.OurRating ?? 0)
                .ThenByDescending(c => c.Show.ExternalRating ?? 0)
                .ThenByDescending(c => c.Show.Popularity)
                .Select(c => Entry(c.Show, c.OurRating is >= ShowTags.FanFavoriteMinStars ? c.OurRating.Value : 0)));

            // Value: how much better it rates from the turn; the episode is where it gets good. Most popular first:
            // ordered by the lift instead, thinly rated old shows with a few 9.5s led the list.
            Add(WorthTheWait, genre, inGenre
                .Where(c => c.Turn is { } turn && InsightMath.Reaches(turn.After - turn.Before, WorthTheWaitMinLift) && c.Show.ExternalRating >= WorthTheWaitMinRating)
                .OrderByDescending(c => c.Show.Popularity)
                .Select(c => Entry(c.Show, InsightMath.Round(c.Turn!.After - c.Turn.Before)) with
                {
                    EpisodeId = c.Turn.EpisodeId,
                    SeasonNumber = c.Turn.SeasonNumber,
                    EpisodeNumber = c.Turn.EpisodeNumber,
                    EpisodeTitle = c.Turn.Title
                }));

            // Value: the finale's rating. No episode: naming the finale would spoil it.
            Add(GreatEndings, genre, inGenre
                .Where(c => IsGreatEnding(c.Landing) && c.Show.ExternalRating >= GreatEndingsMinRating)
                .OrderByDescending(c => c.Show.Popularity)
                .ThenByDescending(c => c.Landing!.FinaleRating)
                .Select(c => Entry(c.Show, c.Landing!.FinaleRating)));

            // Value: the score. Scores cap at 100, so popularity orders the best.
            Add(WorthYourTime, genre, inGenre
                .Where(c => c.WorthIt is { Verdict: WorthItVerdicts.WorthIt })
                .OrderByDescending(c => c.WorthIt!.Score)
                .ThenByDescending(c => c.Show.Popularity)
                .Select(c => Entry(c.Show, c.WorthIt!.Score)));
        }

        return entries;

        void Add(string list, string genre, IEnumerable<DiscoveryEntry> ranked)
        {
            var rank = 0;
            foreach (var entry in ranked.Take(ListLength))
            {
                entries.Add(entry with { List = list, Genre = genre, Rank = rank++ });
            }
        }

        static DiscoveryEntry Entry(ShowCopy show, double value, EpisodeCopy? episode = null) => new(
            "", "", 0, show.ShowId, show.Title, show.PosterUrl, show.ExternalRating, value,
            episode?.EpisodeId, episode?.SeasonNumber, episode?.EpisodeNumber, episode?.Title);
    }
}
