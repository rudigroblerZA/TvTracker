namespace Catalog.SyncWorker;

/// <summary>
/// Runs a catalog replay in the background, one at a time. The replay endpoint answers straight away, so a caller's
/// timeout and retry can't start a second replay while the first is still publishing.
/// </summary>
public sealed partial class CatalogReplayRunner(IServiceScopeFactory scopeFactory, IHostApplicationLifetime lifetime, ILogger<CatalogReplayRunner> logger)
{
    private int _running;

    /// <summary>
    /// Starts a replay, or returns false when one is already running.
    /// </summary>
    public bool TryStart()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return false;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CatalogSynchronizer>().ReplayAllAsync(lifetime.ApplicationStopping);
            }
            catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
            {
                ReplayStopped(logger);
            }
            catch (Exception ex)
            {
                ReplayFailed(logger, ex);
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        });

        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog replay stopped: the worker is shutting down")]
    private static partial void ReplayStopped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Catalog replay failed")]
    private static partial void ReplayFailed(ILogger logger, Exception exception);
}
