using Financials.API.Payments;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Financials.API.Services;

/// <summary>
/// Ends subscriptions whose paid period is over, hourly, so a provider's lost or late "ended" webhook can't leave someone
/// on a plan nobody pays for.
/// <list type="bullet">
/// <item><b>Renewing:</b> ended once the period is over by more than <see cref="PaymentOptions.GraceDays"/>, so a renewal
/// that arrives a day late doesn't take the plan away meanwhile.</item>
/// <item><b>Cancelled:</b> ended as soon as the period is over, the date the plan page gave; no renewal is coming.</item>
/// <item><b>Reminders:</b> the same hourly pass tells a member whose yearly plan renews within
/// <see cref="PaymentOptions.RenewalReminderDays"/> days, once per renewal.</item>
/// <item><b>One at a time:</b> a subscription that fails is logged and left for the next run, and doesn't hold up the rest.</item>
/// </list>
/// </summary>
public sealed partial class SubscriptionLapse(IServiceScopeFactory scopes, TimeProvider time, IOptions<PaymentOptions> options, ILogger<SubscriptionLapse> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>
    /// Whether an active subscription has lapsed: its period ended more than the grace period ago.
    /// </summary>
    internal static bool Lapsed(Subscription subscription, DateTime nowUtc, int graceDays) =>
        subscription.Status == SubscriptionStatus.Active
        && subscription.CurrentPeriodEndUtc.AddDays(subscription.CancelAtPeriodEnd ? 0 : graceDays) < nowUtc;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(3), time, stoppingToken);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await EndLapsedAsync(stoppingToken);
                await RemindAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RunFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Whether a subscription's member is due a reminder that it renews: a yearly one that will renew (not cancelled),
    /// within <paramref name="days"/> of its period end, not yet reminded of this renewal.
    /// </summary>
    internal static bool DueReminder(Subscription subscription, DateTime nowUtc, int days) =>
        days > 0
        && subscription is { Status: SubscriptionStatus.Active, CancelAtPeriodEnd: false, Interval: PlanPrices.Year }
        && subscription.CurrentPeriodEndUtc > nowUtc && subscription.CurrentPeriodEndUtc <= nowUtc.AddDays(days)
        && subscription.RenewalRemindedForUtc != subscription.CurrentPeriodEndUtc;

    /// <summary>
    /// Tells the members whose yearly plan renews soon, once per renewal.
    /// </summary>
    private async Task RemindAsync(CancellationToken ct)
    {
        // Off at 0: nothing is then due, and the query below finds nothing.
        var days = options.Value.RenewalReminderDays;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinancialsContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<IIntegrationEventOutbox>();
        var now = time.GetUtcNow().UtcDateTime;
        var soon = (await db.Subscriptions
                .Where(s => s.Status == SubscriptionStatus.Active && s.CurrentPeriodEndUtc > now && s.CurrentPeriodEndUtc <= now.AddDays(days))
                .ToListAsync(ct))
            .Where(s => DueReminder(s, now, days))
            .ToList();
        foreach (var subscription in soon)
        {
            subscription.RenewalRemindedForUtc = subscription.CurrentPeriodEndUtc;
            outbox.Add(new BillingNoticeIntegrationEvent(subscription.UserId, BillingNotices.RenewsSoon,
                subscription.Plan, new DateTimeOffset(subscription.CurrentPeriodEndUtc, TimeSpan.Zero), subscription.Amount, subscription.Currency));
        }
        if (soon.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
            MembersReminded(logger, soon.Count, days);
        }
    }

    private async Task EndLapsedAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinancialsContext>();
        var ledger = scope.ServiceProvider.GetRequiredService<SubscriptionLedger>();
        var outbox = scope.ServiceProvider.GetRequiredService<IIntegrationEventOutbox>();
        var now = time.GetUtcNow();
        // Every active one past its period end (a range on the period index), then Lapsed alone decides.
        var lapsed = (await db.Subscriptions.AsNoTracking()
                .Where(s => s.Status == SubscriptionStatus.Active && s.CurrentPeriodEndUtc < now.UtcDateTime)
                .ToListAsync(ct))
            .Where(s => Lapsed(s, now.UtcDateTime, options.Value.GraceDays))
            .Select(s => s.Id)
            .ToList();
        foreach (var id in lapsed)
        {
            try
            {
                var subscription = await db.Subscriptions.SingleAsync(s => s.Id == id, ct);
                await ledger.EndAsync(subscription, now, ct);
                await db.SaveChangesAsync(ct);
                await outbox.PublishAddedAsync(ct);
                SubscriptionLapsed(logger, subscription.Id, subscription.UserId, subscription.CurrentPeriodEndUtc);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                EndingFailed(logger, ex, id);
            }
            finally
            {
                // Nothing a failed one left tracked rides along with the next one's save.
                db.ChangeTracker.Clear();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ending lapsed subscriptions failed; trying again in an hour")]
    private static partial void RunFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reminded {Count} members that their yearly plan renews within {Days} days")]
    private static partial void MembersReminded(ILogger logger, int count, int days);

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription {Subscription} of {UserId} lapsed on {PeriodEnd:d}")]
    private static partial void SubscriptionLapsed(ILogger logger, Guid subscription, string userId, DateTime periodEnd);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ending lapsed subscription {Subscription} failed; trying again next run")]
    private static partial void EndingFailed(ILogger logger, Exception exception, Guid subscription);
}
