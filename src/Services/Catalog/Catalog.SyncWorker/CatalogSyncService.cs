using Catalog.SyncWorker.Providers;
namespace Catalog.SyncWorker;

/// <summary>
/// Every minute: publish EpisodeAired for episodes that just aired.
/// Every hour (and at startup): mark what the provider changed as due (<see cref="ProviderChanges"/>), import featured
/// shows, refresh shows that are due, resolve similar shows.
/// </summary>
public sealed partial class CatalogSyncService(IServiceScopeFactory scopeFactory, ProviderChanges changes, TimeProvider time, ILogger<CatalogSyncService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SyncInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset? lastSync = null;
        using var timer = new PeriodicTimer(Tick);

        do
        {
            try
            {
                var now = time.GetUtcNow();
                if (lastSync is null || now - lastSync >= SyncInterval)
                {
                    // What the provider changed is due now; failing to read its list only leaves the schedule to it.
                    try
                    {
                        await changes.MarkAsync(stoppingToken);
                    }
                    catch (HttpRequestException ex)
                    {
                        UpdateListsUnreadable(logger, ex);
                    }
                    await RunAsync(async s =>
                    {
                        int imported, refreshed;
                        using (ProviderCaller.Begin("featured-import", ProviderLane.Background))
                        {
                            imported = await s.ImportFeaturedAsync(stoppingToken);
                        }
                        using (ProviderCaller.Begin("refresh", ProviderLane.Background))
                        {
                            refreshed = await s.RefreshDueAsync(stoppingToken);
                        }
                        var similar = await s.ResolveSimilarShowsAsync(stoppingToken);
                        CatalogSynced(logger,
                            imported, refreshed, similar);
                    });
                    lastSync = now;
                }

                await RunAsync(async s =>
                {
                    var aired = await s.PublishAiredEpisodesAsync(stoppingToken);
                    if (aired > 0)
                    {
                        AiredEpisodesPublished(logger, aired);
                    }
                });
            }
            // Not only "not an OperationCanceledException": a request that times out is a TaskCanceledException too, and
            // one escaping here would stop the whole service.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                SyncFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunAsync(Func<CatalogSynchronizer, Task> work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<CatalogSynchronizer>());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the provider's update lists; refreshing on schedule")]
    private static partial void UpdateListsUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog sync: {Imported} imported, {Refreshed} refreshed, {Similar} similar lists updated")]
    private static partial void CatalogSynced(ILogger logger, int imported, int refreshed, int similar);

    [LoggerMessage(Level = LogLevel.Information, Message = "Published EpisodeAired for {Count} episodes")]
    private static partial void AiredEpisodesPublished(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Catalog sync failed; will retry on the next tick")]
    private static partial void SyncFailed(ILogger logger, Exception exception);
}
