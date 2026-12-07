using Analytics.Data;

namespace Analytics.Worker.Insights;

/// <summary>
/// Each show's DNA in a table of its own (<see cref="ShowDnaRow"/>), from its document's <see cref="ShowInsights.Dna"/>,
/// for comparing shows with each other (<see cref="Recommender"/>). When any show's DNA changed, every stored "for you"
/// list is due to be worked out again: any member's picks can depend on any show's DNA.
/// </summary>
public sealed class DnaList : IListInsight
{
    public ListBuilder Begin(InsightSources sources) => new Builder(sources.ComputedAtUtc);

    private sealed class Builder(DateTime computedAtUtc) : ListBuilder<ShowDnaRow>(db => db.Dna)
    {
        private readonly List<ShowDnaRow> rows = [];

        public override string Name => "dna";

        public override void Add(ShowInsightContext show, ShowInsights insights)
        {
            if (insights.Dna is not { Traits.Count: > 0 } dna)
            {
                return;
            }
            // Keys in order, as the stored row is read back, so an unchanged DNA compares equal.
            rows.Add(new ShowDnaRow
            {
                ShowId = show.ShowId,
                Traits = dna.Traits.OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Value)
            });
        }

        protected override IReadOnlyCollection<ShowDnaRow> Rows() => rows;

        public override async Task ReplaceAsync(AnalyticsContext db, CancellationToken ct)
        {
            await base.ReplaceAsync(db, ct);
            db.ChangeTracker.DetectChanges();
            if (db.ChangeTracker.Entries<ShowDnaRow>().Any(e => e.State != Microsoft.EntityFrameworkCore.EntityState.Unchanged))
            {
                await db.MarkAllRecommendationsDueAsync(new DateTimeOffset(DateTime.SpecifyKind(computedAtUtc, DateTimeKind.Utc)), ct);
            }
        }
    }
}
