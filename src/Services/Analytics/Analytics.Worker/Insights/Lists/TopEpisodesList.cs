using Analytics.Data;

namespace Analytics.Worker.Insights;

/// <summary>
/// Top episodes overall (genre "") and per genre; which episodes and in what order is <see cref="TopEpisodeLists"/>.
/// </summary>
public sealed class TopEpisodesList : IListInsight
{
    public ListBuilder Begin(InsightSources sources) => new Builder();

    private sealed class Builder() : ListBuilder<TopEpisodeRow>(db => db.TopEpisodes)
    {
        private readonly List<TopEpisodeCandidate> candidates = [];

        public override string Name => "top-episodes";

        public override void Add(ShowInsightContext show, ShowInsights insights) =>
            candidates.AddRange(TopEpisodeLists.CandidatesOf(show));

        protected override IReadOnlyCollection<TopEpisodeRow> Rows() => TopEpisodeLists.Ranked(candidates)
            .Select(e => new TopEpisodeRow
            {
                Genre = e.Genre,
                Rank = e.Rank,
                EpisodeId = e.Episode.EpisodeId,
                ShowId = e.Show.ShowId,
                ShowTitle = e.Show.Title,
                PosterUrl = e.Show.PosterUrl,
                SeasonNumber = e.Episode.SeasonNumber,
                EpisodeNumber = e.Episode.EpisodeNumber,
                Title = e.Episode.Title,
                AirsAtUtc = e.Episode.AirsAtUtc,
                ExternalRating = e.Episode.ExternalRating!.Value,
                OurRating = e.OurRating,
                OurRatingCount = e.OurRatingCount
            })
            .ToList();
    }
}
