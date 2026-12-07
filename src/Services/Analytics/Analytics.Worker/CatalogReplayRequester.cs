using Analytics.Data;
using Microsoft.EntityFrameworkCore;
using Polly;

namespace Analytics.Worker;

/// <summary>
/// Backfill: when Analytics has no shows yet (first deployment, or a new database), or holds cast credits from before
/// catalog events carried person ids, or shows from before they carried creatives or their network, or from before their keywords, cast names and
/// similar shows were kept (what recommendations go by), asks the catalog sync worker to
/// republish every show, its episodes, and people's careers.
/// Shows imported before then reach it like new ones. Our users' earlier ratings aren't replayed; they accumulate.
/// </summary>
public sealed partial class CatalogReplayRequester(
    IServiceScopeFactory scopeFactory, HttpClient http, ILogger<CatalogReplayRequester> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);
    private const int MaxAttempts = 40;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AnalyticsContext>();
            var hasShows = await db.Shows.AnyAsync(stoppingToken);
            var castWithoutPersonIds = await db.Cast.AnyAsync(c => c.PersonId == null, stoppingToken);
            var showsWithoutCreatives = await db.Shows.AnyAsync(s => !s.CreativesKnown || !s.NetworkKnown || !s.FeaturesKnown, stoppingToken);
            if (hasShows && !castWithoutPersonIds && !showsWithoutCreatives)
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
                // Accepted: the replay is under way whatever the body says, so it's never asked for again.
                if (await AlreadyRunningAsync(response, stoppingToken))
                {
                    ReplayAlreadyRunning(logger);
                }
                else
                {
                    ReplayStarted(logger);
                }
                return;
            }
            // Nothing but being stopped ends this early: a fault here must not take the worker, and its event handlers,
            // down. Not reachable yet (refused or failed, timed out, the circuit open) is expected while the stack
            // starts and is logged quietly; anything else is said aloud, and tried again all the same, since some of it
            // passes too (Keycloak not knowing the service client until Identity has started).
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                if (ex is HttpRequestException or ExecutionRejectedException or OperationCanceledException)
                {
                    SyncWorkerNotReachableYet(logger, ex, attempt);
                }
                else
                {
                    ReplayRequestFailed(logger, ex, attempt);
                }
                await Task.Delay(RetryDelay, stoppingToken);
            }
        }

        SyncWorkerUnreachable(logger);
    }

    /// <summary>
    /// What the answer says of whether a replay was already running; false when it doesn't say.
    /// </summary>
    private static async Task<bool> AlreadyRunningAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<ReplayResult>(ct))?.Started == false;
        }
        // A body that isn't the JSON expected, in any of the ways reading it can fail.
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException or HttpRequestException)
        {
            return false;
        }
    }

    private sealed record ReplayResult(bool? Started);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog replay already running")]
    private static partial void ReplayAlreadyRunning(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog replay started; shows and episodes arrive as catalog events")]
    private static partial void ReplayStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Catalog sync worker not reachable yet (attempt {Attempt})")]
    private static partial void SyncWorkerNotReachableYet(ILogger logger, Exception exception, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Asking the catalog sync worker for a replay failed (attempt {Attempt}); trying again")]
    private static partial void ReplayRequestFailed(ILogger logger, Exception exception, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't reach the catalog sync worker to replay the catalog; Analytics fills only from new catalog events")]
    private static partial void SyncWorkerUnreachable(ILogger logger);
}
