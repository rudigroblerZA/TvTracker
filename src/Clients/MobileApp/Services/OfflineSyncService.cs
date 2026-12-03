using Microsoft.Extensions.Logging;
using TvTracker.UI.Services;

namespace TvTracker.Mobile.Services;

/// <summary>
/// Replays changes queued while offline, oldest first, when the connection comes back
/// (and at start-up). Watched marks carry their original time, so the most recent change wins on the server.
/// The sending itself is the shared UI's <see cref="OfflineChanges"/>; this decides when.
/// </summary>
public sealed class OfflineSyncService(
    SqliteOfflineStore store,
    IServiceScopeFactory scopeFactory,
    ILogger<OfflineSyncService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _retryTimer;

    public void Start()
    {
        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess == NetworkAccess.Internet)
            {
                _ = SyncAsync();
            }
        };

        // While changes are waiting, retry every 30 seconds in case the server was down rather than the network.
        store.RequestQueued += () => _retryTimer ??= new Timer(_ => _ = SyncAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

        _ = SyncAsync();
    }

    public async Task SyncAsync()
    {
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            // Nothing to send on, but the banner can say how many wait (at start-up, with changes from last time).
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<OfflineChanges>().CountAsync();
            return;
        }
        if (!await _gate.WaitAsync(0))
        {
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            // Sends them, and tells the banner what is left and what the service wouldn't take.
            if (await scope.ServiceProvider.GetRequiredService<OfflineChanges>().SendAsync() == 0)
            {
                StopRetrying();
            }
        }
        catch (HttpRequestException)
        {
            // Still offline (the token couldn't be renewed, say); the next connectivity change or retry tick will try again.
        }
        catch (SignInRequiredException)
        {
            logger.LogInformation("Offline changes are waiting for the user to sign in again");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopRetrying()
    {
        _retryTimer?.Dispose();
        _retryTimer = null;
    }
}
