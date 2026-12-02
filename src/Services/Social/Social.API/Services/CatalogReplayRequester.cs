using Microsoft.EntityFrameworkCore;
using Social.Data;

namespace Social.API.Services;

/// <summary>
/// Backfill: when Social has no shows yet (its first start), or episodes from before it kept air times or runtimes, asks the catalog
/// sync worker to republish the catalog, so the feed can name shows and progress can count aired episodes. Analytics
/// does the same on its first start.
/// </summary>
public sealed partial class CatalogReplayRequester(IServiceScopeFactory scopeFactory, HttpClient http, ILogger<CatalogReplayRequester> logger)
    : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);
    private const int MaxAttempts = 40;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SocialContext>();
            if (await db.Shows.AnyAsync(stoppingToken) && await db.Episodes.AnyAsync(e => e.AirsAtUtc != null, stoppingToken)
                && await db.Episodes.AnyAsync(e => e.RuntimeMinutes != null, stoppingToken))
            {
                return;
            }
        }

        // The sync worker starts after this service is healthy (so no catalog events are missed); keep trying until it's up.
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                using var response = await http.PostAsync("api/v1/imports/replay", null, stoppingToken);
                response.EnsureSuccessStatusCode();
                ReplayRequested(logger);
                return;
            }
            catch (HttpRequestException ex)
            {
                SyncWorkerNotReachableYet(logger, ex, attempt);
                await Task.Delay(RetryDelay, stoppingToken);
            }
        }

        SyncWorkerUnreachable(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Asked the catalog sync worker to replay the catalog for Social's copy")]
    private static partial void ReplayRequested(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Catalog sync worker not reachable yet (attempt {Attempt})")]
    private static partial void SyncWorkerNotReachableYet(ILogger logger, Exception exception, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't reach the catalog sync worker to replay the catalog; Social fills only from new catalog events")]
    private static partial void SyncWorkerUnreachable(ILogger logger);
}
