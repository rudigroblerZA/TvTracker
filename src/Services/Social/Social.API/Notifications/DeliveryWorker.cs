using Microsoft.EntityFrameworkCore;
using Social.Data;

namespace Social.API.Notifications;

/// <summary>
/// Sends queued deliveries whose time has come. Failed sends are retried with backoff, up to
/// <see cref="MaxAttempts"/> times. What became of each is saved before the next is sent, so nothing that goes wrong
/// later in a batch has those already sent go out again.
/// </summary>
public sealed partial class DeliveryWorker(IServiceScopeFactory scopeFactory, TimeProvider time, ILogger<DeliveryWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 4;
    private const int BatchSize = 100;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                int processed;
                do
                {
                    processed = await ProcessBatchAsync(stoppingToken);
                }
                while (processed == BatchSize && !stoppingToken.IsCancellationRequested);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                BatchFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// Sends the deliveries that are due, oldest first, up to a batch; returns how many it took.
    /// </summary>
    internal async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SocialContext>();
        var senders = scope.ServiceProvider.GetServices<IChannelSender>().ToDictionary(s => s.Channel);
        var now = time.GetUtcNow().UtcDateTime;

        var due = await db.Deliveries
            .Include(d => d.InboxItem)
            .Where(d => d.Status == DeliveryStatus.Pending && d.ScheduledForUtc <= now)
            .OrderBy(d => d.ScheduledForUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        foreach (var delivery in due)
        {
            await TrySendAsync(delivery, senders, now, ct);
            try
            {
                // It has been sent by now, also when the service is stopping.
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (DbUpdateConcurrencyException)
            {
                // The member was deleted meanwhile, and the delivery with them.
                db.Entry(delivery).State = EntityState.Detached;
            }
        }
        return due.Count;
    }

    private async Task TrySendAsync(Delivery delivery, Dictionary<DeliveryChannel, IChannelSender> senders, DateTime now, CancellationToken ct)
    {
        delivery.Attempts++;

        if (!senders.TryGetValue(delivery.Channel, out var sender))
        {
            delivery.Status = DeliveryStatus.Skipped;
            delivery.LastError = "No sender for this channel.";
            return;
        }

        SendResult result;
        try
        {
            result = await sender.SendAsync(delivery, ct);
        }
        // A timeout of the sender's own is a cancellation too, and a failure like any other.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            result = new SendResult(false, ex.Message);
        }

        if (result.Success)
        {
            delivery.Status = DeliveryStatus.Sent;
            delivery.SentAtUtc = now;
            delivery.LastError = null;
        }
        else if (result.Skipped)
        {
            delivery.Status = DeliveryStatus.Skipped;
            delivery.LastError = Truncate(result.Error);
        }
        else if (delivery.Attempts >= MaxAttempts)
        {
            delivery.Status = DeliveryStatus.Failed;
            delivery.LastError = Truncate(result.Error);
            DeliveryFailedPermanently(logger, delivery.Id, delivery.Channel, result.Error);
        }
        else
        {
            // Retry after 1, 4, 9 minutes.
            delivery.ScheduledForUtc = now.AddMinutes(delivery.Attempts * delivery.Attempts);
            delivery.LastError = Truncate(result.Error);
        }
    }

    private static string? Truncate(string? s) => s is { Length: > 1000 } ? s[..1000] : s;

    [LoggerMessage(Level = LogLevel.Error, Message = "Delivery batch failed")]
    private static partial void BatchFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {DeliveryId} ({Channel}) failed permanently: {Error}")]
    private static partial void DeliveryFailedPermanently(ILogger logger, Guid deliveryId, DeliveryChannel channel, string? error);
}
