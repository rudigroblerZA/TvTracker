using Analytics.Worker.Insights;

namespace Analytics.Worker;

/// <summary>
/// Recomputes all insights shortly after startup, then every <c>Analytics:RefreshInterval</c> (default one hour), and
/// scores the season calls whose seasons are over.
/// </summary>
public sealed partial class InsightsRefresher(IServiceScopeFactory scopeFactory, IConfiguration configuration, TimeProvider time, InsightsRunStatus status,
    ILogger<InsightsRefresher> logger)
    : BackgroundService
{
    /// <summary>
    /// Gives the event consumers (and a catalog replay) a head start before the first run.
    /// </summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How often every show's tags and DNA are sent, not just the changed ones (and on the first run after starting).
    /// </summary>
    private static readonly TimeSpan FullSyncInterval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = configuration.GetValue("Analytics:RefreshInterval", TimeSpan.FromHours(1));
        var firstRunDelay = configuration.GetValue("Analytics:StartupDelay", StartupDelay);
        status.Schedule(firstRunDelay, interval);
        await Task.Delay(firstRunDelay, stoppingToken);

        using var timer = new PeriodicTimer(interval);
        var lastFullSync = DateTimeOffset.MinValue;
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var publishAll = time.GetUtcNow() - lastFullSync >= FullSyncInterval;
                await scope.ServiceProvider.GetRequiredService<InsightsPipeline>().RunAsync(stoppingToken, publishAll);
                if (publishAll)
                {
                    lastFullSync = time.GetUtcNow();
                }
                status.Succeeded();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                status.Failed(ex);
                ComputingInsightsFailed(logger, ex);
            }

            // After the documents, whose season verdicts say a season is over; on its own, so one failing doesn't stop the other.
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SeasonCallScorer>().ScoreAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ScoringSeasonCallsFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Computing insights failed; will retry at the next interval")]
    private static partial void ComputingInsightsFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Scoring season calls failed; will retry at the next interval")]
    private static partial void ScoringSeasonCallsFailed(ILogger logger, Exception exception);
}
