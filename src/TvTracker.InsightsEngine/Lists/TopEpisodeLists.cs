namespace TvTracker.InsightsEngine;

/// <summary>
/// An episode that may enter the top-episode lists.
/// </summary>
/// <param name="Ours">Our users' stars for it, summed and counted (none when too few to show).</param>
/// <param name="Score">Its <see cref="ShowInsightContext.ListScore"/>.</param>
public sealed record TopEpisodeCandidate(ShowCopy Show, EpisodeCopy Episode, (int Sum, int Count) Ours, double Score);

/// <summary>
/// An episode's place in one top-episode list.
/// </summary>
/// <param name="Genre">The genre the list is for; "" for the overall one.</param>
/// <param name="Rank">From 0, best first.</param>
/// <param name="OurRating">Our users' average stars; null below the minimum number of ratings.</param>
public sealed record TopEpisodeEntry(string Genre, int Rank, ShowCopy Show, EpisodeCopy Episode, double? OurRating, int OurRatingCount);

/// <summary>
/// Top episodes overall (genre "") and per genre, ranked by <see cref="ShowInsightContext.ListScore"/>, from
/// <see cref="ShowInsightContext.WellRated"/> shows only. Ties go to the more popular show.
/// </summary>
public static class TopEpisodeLists
{
    public const int TopEpisodesPerList = 50;

    /// <summary>
    /// A show contributes at most this many episodes to a list, so one show can't fill it.
    /// </summary>
    public const int MaxEpisodesPerShow = 2;

    /// <summary>
    /// The show's episodes for the lists: its best rated, or none when it isn't <see cref="ShowInsightContext.WellRated"/>.
    /// </summary>
    public static IEnumerable<TopEpisodeCandidate> CandidatesOf(ShowInsightContext show) => show.WellRated
        ? show.RatedAired
            .OrderByDescending(e => e.ExternalRating)
            .Take(MaxEpisodesPerShow)
            .Select(e => new TopEpisodeCandidate(show.Show, e, show.OurEpisodeRatings(e.EpisodeId), show.ListScore(e)))
        : [];

    /// <summary>
    /// The overall list and one for each genre a candidate's show has, each ranked from 0 and cut to
    /// <see cref="TopEpisodesPerList"/>.
    /// </summary>
    public static List<TopEpisodeEntry> Ranked(IEnumerable<TopEpisodeCandidate> candidates)
    {
        var ordered = candidates
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Show.Popularity)
            .ToList();

        var lists = new[] { (Genre: "", Items: ordered) }
            .Concat(ordered.SelectMany(c => c.Show.Genres).Distinct()
                .Select(g => (Genre: g, Items: ordered.Where(c => c.Show.Genres.Contains(g)).ToList())));

        return lists
            .SelectMany(list => list.Items.Take(TopEpisodesPerList).Select((c, rank) =>
            {
                var ours = InsightMath.Pair(null, c.Ours);
                return new TopEpisodeEntry(list.Genre, rank, c.Show, c.Episode, ours.Ours, ours.OurCount);
            }))
            .ToList();
    }
}
