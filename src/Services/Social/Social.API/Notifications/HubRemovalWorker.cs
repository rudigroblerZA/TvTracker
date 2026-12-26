using Microsoft.EntityFrameworkCore;
using Social.Data;

namespace Social.API.Notifications;

/// <summary>
/// Wakes <see cref="HubRemovalWorker"/> when a phone is removed.
/// </summary>
public sealed class HubRemovalSignal : WorkSignal;

/// <summary>
/// Takes phones that were removed, and those of deleted members, off Notification Hubs (<see cref="HubRemoval"/>), where
/// each is kept with the member's id and the phone's push token. Apart from the removing, which mustn't wait on another
/// company's service, and for as long as it takes: a hub that doesn't answer is asked again after a wait that grows to a day.
/// </summary>
public sealed partial class HubRemovalWorker(IServiceScopeFactory scopes, HubRemovalSignal signal, TimeProvider time, ILogger<HubRemovalWorker> logger) : BackgroundService
{
    // For those tried again, and deleted members' phones. One just removed raises the signal: until it is off, it still
    // gets its last member's alerts.
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await RemoveNextAsync(stoppingToken))
                {
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LookFailed(logger, ex);
            }
            await signal.WaitAsync(Interval, stoppingToken);
        }
    }

    /// <summary>
    /// Takes the next phone that is due off the hub. False when there was none, or the hub wouldn't: the others wait for
    /// the next look then, as it is most likely the hub and not the phone. Two of this service doing the same one do no harm.
    /// </summary>
    internal async Task<bool> RemoveNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SocialContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var removal = await db.HubRemovals.AsNoTracking().Where(r => r.DueAtUtc <= now).OrderBy(r => r.DueAtUtc).FirstOrDefaultAsync(ct);
        if (removal is null)
        {
            return false;
        }
        var row = db.HubRemovals.Where(r => r.DeviceId == removal.DeviceId);
        try
        {
            await scope.ServiceProvider.GetRequiredService<NotificationHubPush>().UnregisterAsync(removal.DeviceId, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var attempts = removal.Attempts + 1;
            var wait = RetryAfter(attempts);
            NotRemoved(logger, ex, removal.DeviceId, attempts, wait);
            await row.ExecuteUpdateAsync(r => r.SetProperty(x => x.DueAtUtc, now + wait).SetProperty(x => x.Attempts, attempts), ct);
            return false;
        }
        await row.ExecuteDeleteAsync(ct);
        return true;
    }

    /// <summary>
    /// A minute, then twice as long each time, to a day at most.
    /// </summary>
    internal static TimeSpan RetryAfter(int attempts) => TimeSpan.FromMinutes(Math.Min(24 * 60, Math.Pow(2, Math.Max(0, attempts - 1))));

    [LoggerMessage(Level = LogLevel.Error, Message = "Looking for phones to take off Notification Hubs failed")]
    private static partial void LookFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The phone {DeviceId} couldn't be taken off Notification Hubs (attempt {Attempts}); it is tried again in {Wait}")]
    private static partial void NotRemoved(ILogger logger, Exception ex, Guid deviceId, int attempts, TimeSpan wait);
}
