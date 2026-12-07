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
/// <see cref="PaymentOptions.EarlyRenewalReminderDays"/> days and again within
/// <see cref="PaymentOptions.RenewalReminderDays"/>, once each per renewal, and a member on a monthly plan every
/// <see cref="PaymentOptions.ContinuingReminderMonths"/> months that it is still running.</item>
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
    /// Whether a yearly plan's member is due the earlier of its two reminders: it will renew within
    /// <paramref name="earlyDays"/> but not yet within <paramref name="days"/> (the later reminder's time), and this
    /// renewal hasn't had its early reminder. Never when the early reminder wouldn't come before the later one, nor
    /// when the later one is off (<paramref name="days"/> is 0): that switches a yearly plan's reminders off.
    /// </summary>
    internal static bool DueEarlyReminder(Subscription subscription, DateTime nowUtc, int earlyDays, int days) =>
        days > 0 && earlyDays > days
        && subscription is { Status: SubscriptionStatus.Active, CancelAtPeriodEnd: false, Interval: PlanPrices.Year }
        && subscription.CurrentPeriodEndUtc > nowUtc.AddDays(days) && subscription.CurrentPeriodEndUtc <= nowUtc.AddDays(earlyDays)
        && subscription.EarlyRenewalRemindedForUtc != subscription.CurrentPeriodEndUtc;

    /// <summary>
    /// Whether a monthly plan's member is due the reminder that it is still running: it will renew (not cancelled), and
    /// <paramref name="months"/> have passed since the last such reminder, or since it began when there has been none.
    /// Not while its payment is overdue: the reminder names the next payment's date, and waits until there is one.
    /// </summary>
    internal static bool DueContinuingReminder(Subscription subscription, DateTime nowUtc, int months) =>
        months > 0
        && subscription is { Status: SubscriptionStatus.Active, CancelAtPeriodEnd: false, Interval: PlanPrices.Month }
        && subscription.CurrentPeriodEndUtc > nowUtc
        && (subscription.ContinuingRemindedAtUtc ?? subscription.CreatedAtUtc).AddMonths(months) <= nowUtc;

    /// <summary>
    /// Tells the members whose yearly plan renews soon (twice per renewal: well ahead, then shortly before) and those
    /// whose monthly plan has run another half year.
    /// </summary>
    internal async Task RemindAsync(CancellationToken ct)
    {
        // Off at 0: nothing is then due.
        var (days, earlyDays, months) = (options.Value.RenewalReminderDays, options.Value.EarlyRenewalReminderDays, options.Value.ContinuingReminderMonths);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinancialsContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<IIntegrationEventOutbox>();
        var now = time.GetUtcNow().UtcDateTime;
        var renewsBy = now.AddDays(Math.Max(days, earlyDays));
        // A few days wide of the rule, which counts in calendar months: the rules below decide, this only keeps the
        // hourly pass from loading every monthly plan.
        var remindedBefore = now.AddMonths(-Math.Max(months, 0)).AddDays(3);
        // The plans that will renew and may be due: the yearly ones near their renewal, and the monthly ones whose
        // last reminder (or start) is about that long ago.
        var candidates = await db.Subscriptions
            .Where(s => s.Status == SubscriptionStatus.Active && !s.CancelAtPeriodEnd && s.CurrentPeriodEndUtc > now
                && (months > 0 && s.Interval == PlanPrices.Month && (s.ContinuingRemindedAtUtc ?? s.CreatedAtUtc) <= remindedBefore
                    || s.Interval == PlanPrices.Year && s.CurrentPeriodEndUtc <= renewsBy))
            .ToListAsync(ct);
        var (soon, early, continuing) = (0, 0, 0);
        foreach (var subscription in candidates)
        {
            string kind;
            if (DueReminder(subscription, now, days))
            {
                // The later reminder covers the earlier one too, for a plan first seen this close to its renewal.
                (subscription.RenewalRemindedForUtc, subscription.EarlyRenewalRemindedForUtc) = (subscription.CurrentPeriodEndUtc, subscription.CurrentPeriodEndUtc);
                (kind, soon) = (BillingNotices.RenewsSoon, soon + 1);
            }
            else if (DueEarlyReminder(subscription, now, earlyDays, days))
            {
                subscription.EarlyRenewalRemindedForUtc = subscription.CurrentPeriodEndUtc;
                (kind, early) = (BillingNotices.RenewsSoon, early + 1);
            }
            else if (DueContinuingReminder(subscription, now, months))
            {
                subscription.ContinuingRemindedAtUtc = now;
                (kind, continuing) = (BillingNotices.StillSubscribed, continuing + 1);
            }
            else
            {
                continue;
            }
            outbox.Add(new BillingNoticeIntegrationEvent(subscription.UserId, kind,
                subscription.Plan, new DateTimeOffset(subscription.CurrentPeriodEndUtc, TimeSpan.Zero), subscription.Amount, subscription.Currency));
        }
        if (soon + early + continuing > 0)
        {
            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
            MembersReminded(logger, soon, early, continuing);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Reminded members of their plans: {Soon} that a yearly plan renews soon, {Early} well ahead of that, {Continuing} that a monthly plan is still running")]
    private static partial void MembersReminded(ILogger logger, int soon, int early, int continuing);

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription {Subscription} of {UserId} lapsed on {PeriodEnd:d}")]
    private static partial void SubscriptionLapsed(ILogger logger, Guid subscription, string userId, DateTime periodEnd);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ending lapsed subscription {Subscription} failed; trying again next run")]
    private static partial void EndingFailed(ILogger logger, Exception exception, Guid subscription);
}
