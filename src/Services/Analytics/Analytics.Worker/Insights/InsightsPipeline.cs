using System.Text.Json;
using Analytics.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Analytics.Worker.Insights;

/// <summary>
/// Computes every show's insights document, the lists built across shows and the actor insights, from Analytics'
/// copies of the catalog and our users' activity. Runs hourly; the API only reads what this writes.
/// <list type="number">
/// <item>Loads the <see cref="InsightSources"/>, then the shows in batches of <see cref="ShowBatchSize"/>.</item>
/// <item>Builds each show's document by running the <see cref="IShowInsight"/> stages in order.</item>
/// <item>Stores the document, and hands it with the stored one to every <see cref="IInsightPublication"/>.</item>
/// <item>Hands the finished document to every <see cref="IListInsight"/>.</item>
/// <item>Saves each batch's documents and the events they raise (tags, DNA, season verdicts) in one save, then
/// publishes them; at the end, replaces every list in one transaction.</item>
/// </list>
/// <b>One save per batch:</b> the events once went into the outbox after every document was saved, so a run that failed
/// in between had stored documents whose events were never sent, and the next run, comparing with those documents, saw
/// nothing to send. Saved together, a stored document's events are in the outbox, and its publisher sends any left
/// behind.
/// The insights only compute; loading, batching, storage and events all happen here.
/// </summary>
public sealed partial class InsightsPipeline(
    AnalyticsContext db,
    IIntegrationEventOutbox outbox,
    IEnumerable<IShowInsight> stages,
    IEnumerable<IListInsight> lists,
    IEnumerable<IInsightPublication> publications,
    TimeProvider time,
    ILogger<InsightsPipeline> logger)
{

    private const int ShowBatchSize = 100;

    private static readonly RunFacts NoRun = new(0, 0, 0, null, null, null);

    /// <param name="publishAll">Publish every show's tags and DNA, not just the ones that changed.</param>
    /// <returns>How many shows were computed.</returns>
    public async Task<int> RunAsync(CancellationToken ct, bool publishAll = false)
    {
        var sources = await InsightSourcesLoader.LoadAsync(db, time.GetUtcNow(), ct);
        var builders = lists.Select(l => l.Begin(sources)).ToList();
        var published = publications.Select(p => p.Begin(publishAll)).ToList();

        foreach (var batch in sources.Shows.Keys.Chunk(ShowBatchSize))
        {
            var ids = batch.ToList();
            var existing = await db.ShowInsights.Where(i => ids.Contains(i.ShowId)).ToDictionaryAsync(i => i.ShowId, ct);

            foreach (var show in await sources.LoadShowsAsync(db, ids, ct))
            {
                var insights = stages.Aggregate(Blank(show), (document, stage) => stage.Apply(show, document));

                var document = InsightDocuments.Serialize(insights);
                existing.TryGetValue(show.ShowId, out var row);
                using (var previous = row is null ? null : JsonDocument.Parse(row.Document))
                {
                    foreach (var publication in published)
                    {
                        publication.Add(insights, previous?.RootElement);
                    }
                }

                if (row is not null)
                {
                    row.Document = document;
                    row.ComputedAtUtc = sources.ComputedAtUtc;
                }
                else
                {
                    db.ShowInsights.Add(new ShowInsightsRow { ShowId = show.ShowId, Document = document, ComputedAtUtc = sources.ComputedAtUtc });
                }

                foreach (var builder in builders)
                {
                    builder.Add(show, insights);
                }
            }

            var events = published.SelectMany(p => p.TakeEvents()).ToList();
            foreach (var @event in events)
            {
                outbox.Add(@event);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await outbox.PublishAddedAsync(ct);
        }

        // The summaries are put together only when they will be logged.
        if (published.Any(p => p.Count > 0))
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                var changes = string.Join(", ", published.Where(p => p.Count > 0).Select(p => $"{p.Name} for {p.Count} shows"));
                Published(logger, changes);
            }
        }
        await ReplaceListsAsync(builders, ct);

        if (logger.IsEnabled(LogLevel.Information))
        {
            var lists = string.Join(", ", builders.Select(b => $"{b.Name} {b.Count}"));
            InsightsComputed(logger, sources.Shows.Count, lists);
        }
        ForecastsBacktested(logger, sources.Forecasts.Summary);
        return sources.Shows.Count;
    }

    /// <summary>
    /// The document the stages start from: the show, its overall rating, and nothing else yet.
    /// </summary>
    private static ShowInsights Blank(ShowInsightContext show) =>
        new(show.ShowId, show.Show.Title, show.Sources.ComputedAtUtc, show.Rating, [], null, null, null, [], NoRun, null, []);

    private Task ReplaceListsAsync(List<ListBuilder> builders, CancellationToken ct) =>
        // One transaction, so readers never see an empty list mid-refresh. Run through the execution strategy:
        // Aspire's Npgsql integration retries on transient errors and refuses transactions started outside it.
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            foreach (var builder in builders)
            {
                await builder.ReplaceAsync(db, ct);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
        });

    [LoggerMessage(Level = LogLevel.Information, Message = "Published {Changes}")]
    private static partial void Published(ILogger logger, string changes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Computed insights for {Shows} shows; lists: {Lists}")]
    private static partial void InsightsComputed(ILogger logger, int shows, string lists);

    [LoggerMessage(Level = LogLevel.Information, Message = "Forecast backtests: {Forecasts}")]
    private static partial void ForecastsBacktested(ILogger logger, string forecasts);
}
