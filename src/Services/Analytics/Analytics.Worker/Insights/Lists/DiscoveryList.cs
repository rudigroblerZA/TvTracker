using Analytics.Data;

namespace Analytics.Worker.Insights;

/// <summary>
/// The discovery lists (see <see cref="DiscoveryLists"/>, which has their rules), overall (genre "") and per genre.
/// </summary>
public sealed class DiscoveryList : IListInsight
{
    public ListBuilder Begin(InsightSources sources) => new Builder();

    private sealed class Builder() : ListBuilder<DiscoveryRow>(db => db.Discovery)
    {
        private readonly List<DiscoveryCandidate> candidates = [];

        public override string Name => "discovery";

        public override void Add(ShowInsightContext show, ShowInsights insights) =>
            candidates.Add(DiscoveryLists.CandidateOf(show, insights));

        protected override IReadOnlyCollection<DiscoveryRow> Rows() => DiscoveryLists.Ranked(candidates)
            .Select(e => new DiscoveryRow
            {
                List = e.List,
                Genre = e.Genre,
                Rank = e.Rank,
                ShowId = e.ShowId,
                ShowTitle = e.ShowTitle,
                PosterUrl = e.PosterUrl,
                ShowExternalRating = e.ShowExternalRating,
                Value = e.Value,
                EpisodeId = e.EpisodeId,
                SeasonNumber = e.SeasonNumber,
                EpisodeNumber = e.EpisodeNumber,
                EpisodeTitle = e.EpisodeTitle
            })
            .ToList();
    }
}
