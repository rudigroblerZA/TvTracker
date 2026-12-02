using Financials.API.Payments;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Financials.API.IntegrationEvents;

/// <summary>
/// An account was deleted: its running subscriptions are stopped at their providers, so nobody is charged for an account
/// that's gone, its payment records are removed, and their name comes off the payment settings they saved. A provider
/// that doesn't answer is tried again until it does (<see cref="ProviderStop"/>); the records go all the same, as the
/// person asked. The provider's
/// confirmation then finds no subscription here (<see cref="LedgerResult.NotHere"/>).
/// </summary>
public sealed partial class UserDeletedHandler(FinancialsContext db, PaymentProviders providers, TimeProvider time, ILogger<UserDeletedHandler> logger)
    : IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    public async Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // The providers are asked first, outside the inbox's transaction: a slow one mustn't hold it open, and an event
        // delivered again finds nothing running to stop.
        var unstopped = await StopSubscriptionsAsync(e.UserId, ct);
        await db.HandleOnceAsync(e, nameof(UserDeletedHandler), () =>
        {
            db.ProviderStops.AddRange(unstopped.Select(s => Services.ProviderStopper.For(s, "account deleted", time.GetUtcNow().UtcDateTime)));
            return RemoveRecordsAsync(e.UserId, ct);
        }, ct);
    }

    /// <summary>
    /// Stops every running subscription at its provider at once, so nobody is charged for an account that's gone, and
    /// returns the ones a provider didn't stop (down, timing out, not set up): those are left to be tried again, and don't keep the
    /// records.
    /// </summary>
    private async Task<List<Subscription>> StopSubscriptionsAsync(string userId, CancellationToken ct)
    {
        var unstopped = new List<Subscription>();
        foreach (var subscription in await db.Subscriptions.AsNoTracking().Where(s => s.UserId == userId && s.Status == SubscriptionStatus.Active).ToListAsync(ct))
        {
            if (providers.Named(subscription.Provider) is not { } provider)
            {
                // Not set up at the moment (a key unset): it still renews there, so it is left to be tried again too.
                ProviderNotSetUp(logger,
                    subscription.ProviderSubscriptionId, subscription.Provider);
                unstopped.Add(subscription);
                continue;
            }
            try
            {
                await provider.CancelAsync(subscription, now: true, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                StopFailed(logger, ex, subscription.ProviderSubscriptionId, subscription.Provider);
                unstopped.Add(subscription);
            }
        }
        return unstopped;
    }

    /// <summary>
    /// Marks the member's payment records for deletion; the caller saves (the provider keeps its own for its books).
    /// </summary>
    private async Task RemoveRecordsAsync(string userId, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(userId, ct);
        db.Receipts.RemoveRange(await db.Receipts.Where(r => r.UserId == userId).ToListAsync(ct));
        db.Subscriptions.RemoveRange(await db.Subscriptions.Where(s => s.UserId == userId).ToListAsync(ct));
        db.CheckoutSessions.RemoveRange(await db.CheckoutSessions.Where(c => c.UserId == userId).ToListAsync(ct));
        // The settings an admin saved stay in force; who saved them is no longer said.
        foreach (var settings in await db.PaymentSettings.Where(s => s.UpdatedById == userId).ToListAsync(ct))
        {
            (settings.UpdatedBy, settings.UpdatedById) = (null, null);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscription {Subscription} couldn't be stopped: no provider named {Provider} is set up here; it will be tried again")]
    private static partial void ProviderNotSetUp(ILogger logger, string subscription, string provider);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscription {Subscription} couldn't be stopped at {Provider}; it will be tried again")]
    private static partial void StopFailed(ILogger logger, Exception exception, string subscription, string provider);
}
