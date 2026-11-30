using Analytics.Data;

namespace Analytics.Worker.Insights;

/// <summary>
/// Creator fingerprints (<see cref="CreatorFingerprint"/>), one row per creator; whose and what is in one is
/// <see cref="CreatorFingerprints"/>.
/// </summary>
public sealed class CreatorFingerprintList : IListInsight
{
    public ListBuilder Begin(InsightSources sources) => new Builder(sources);

    private sealed class Builder(InsightSources sources) : ListBuilder<CreatorFingerprintRow>(db => db.CreatorFingerprints)
    {
        private readonly Dictionary<Guid, IReadOnlyDictionary<string, double>> dna = [];

        public override string Name => "creators";

        public override void Add(ShowInsightContext show, ShowInsights insights)
        {
            if (CreatorFingerprints.TraitsOf(insights) is { } traits)
            {
                dna[show.ShowId] = traits;
            }
        }

        protected override IReadOnlyCollection<CreatorFingerprintRow> Rows() => CreatorFingerprints
            .Fingerprints(sources.Shows, sources.Creatives, dna, sources.ComputedAtUtc)
            .Select(document => new CreatorFingerprintRow
            {
                PersonId = document.PersonId,
                Document = InsightDocuments.Serialize(document),
                ComputedAtUtc = sources.ComputedAtUtc
            })
            .ToList();
    }
}
