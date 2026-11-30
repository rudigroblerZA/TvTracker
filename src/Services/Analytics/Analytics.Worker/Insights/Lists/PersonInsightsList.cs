using Analytics.Data;

namespace Analytics.Worker.Insights;

/// <summary>
/// Insights for every actor with a catalog id (<see cref="PersonInsights"/>), one row per actor; what is in one is
/// <see cref="PeopleInsights"/>.
/// </summary>
public sealed class PersonInsightsList : IListInsight
{
    public ListBuilder Begin(InsightSources sources) => new Builder(sources);

    private sealed class Builder(InsightSources sources) : ListBuilder<PersonInsightsRow>(db => db.PersonInsights)
    {
        private readonly Dictionary<Guid, RunFacts> runs = [];

        public override string Name => "people";

        public override void Add(ShowInsightContext show, ShowInsights insights) => runs[show.ShowId] = insights.Run;

        protected override IReadOnlyCollection<PersonInsightsRow> Rows() => PeopleInsights
            .Insights(sources.Shows, sources.Cast, sources.FollowersByShow, runs, sources.ComputedAtUtc)
            .Select(insights => new PersonInsightsRow
            {
                PersonId = insights.PersonId,
                Document = InsightDocuments.Serialize(insights),
                ComputedAtUtc = sources.ComputedAtUtc
            })
            .ToList();
    }
}
