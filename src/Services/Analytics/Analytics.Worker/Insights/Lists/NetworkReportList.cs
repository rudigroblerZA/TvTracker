using Analytics.Data;

namespace Analytics.Worker.Insights;

/// <summary>
/// Network report cards (<see cref="NetworkReport"/>), one row per network plus the catalog's baseline; what a card
/// says and which networks get one is <see cref="NetworkReports"/>.
/// </summary>
public sealed class NetworkReportList : IListInsight
{
    public ListBuilder Begin(InsightSources sources) => new Builder(sources);

    private sealed class Builder(InsightSources sources) : ListBuilder<NetworkReportRow>(db => db.NetworkReports)
    {
        private readonly List<NetworkShowFacts> shows = [];

        public override string Name => "networks";

        public override void Add(ShowInsightContext show, ShowInsights insights) => shows.Add(NetworkReports.FactsOf(show, insights));

        protected override IReadOnlyCollection<NetworkReportRow> Rows() => NetworkReports.Reports(shows, sources.ComputedAtUtc)
            .Select(report => new NetworkReportRow
            {
                Network = report.Network,
                Shows = report.Shows,
                Document = InsightDocuments.Serialize(report),
                ComputedAtUtc = sources.ComputedAtUtc
            })
            .ToList();
    }
}
