using Financials.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Financials.API.Payments;

public enum LedgerResult
{
    Applied,

    /// <summary>
    /// Already applied (providers resend).
    /// </summary>
    Duplicate,

    /// <summary>
    /// A payment for a subscription or checkout the app doesn't know (yet: the provider retries).
    /// </summary>
    Unknown,

    /// <summary>
    /// A cancel, resume or end for a subscription the app doesn't have: its account was deleted (which stops the
    /// subscription at the provider, whose confirmation then arrives here), or it was never sold here. Nothing to do, and
    /// nothing a retry would change.
    /// </summary>
    NotHere,

    /// <summary>
    /// A payment the app won't apply: a checkout already used, or a second subscription for someone who has one running.
    /// The provider took the money, so it's logged for a refund.
    /// </summary>
    Refused
}

public static class LedgerResults
{
    /// <summary>
    /// What the provider's webhook is answered with, which decides whether it sends the event again:
    /// <list type="bullet">
    /// <item><b>422 for <see cref="LedgerResult.Unknown"/>,</b> so it retries: a first payment's checkout session may
    /// not be saved yet.</item>
    /// <item><b>409 for <see cref="LedgerResult.Refused"/>:</b> not applied, and logged to be refunded.</item>
    /// <item><b>200 for the rest,</b> including a duplicate and a change to a subscription the app doesn't have (its
    /// account was deleted): a retry would change nothing.</item>
    /// </list>
    /// </summary>
    public static int WebhookStatus(this LedgerResult result) => result switch
    {
        LedgerResult.Unknown => StatusCodes.Status422UnprocessableEntity,
        LedgerResult.Refused => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status200OK
    };
}

/// <summary>
/// Applies a provider's events to the app's sessions, subscriptions and receipts, and says when a member starts or stops
/// paying for a plan (<see cref="SubscriptionStartedIntegrationEvent"/>, <see cref="SubscriptionEndedIntegrationEvent"/>):
/// the plan itself is Identity.API's, which applies them.
/// <list type="bullet">
/// <item><b>Once:</b> each event id is recorded (<see cref="ProcessedPaymentEvent"/>) in the same save as its changes, so a
/// resent event, or two deliveries at once, apply one payment.</item>
/// <item><b>Credited to who checked out:</b> a first payment must name a checkout session the app made, and the
/// subscription is the session's user's; a webhook can't choose whose plan it moves. A purchase the app has itself
/// checked with an app store has no checkout: its caller names the <see cref="Buyer"/>.</item>
/// <item><b>One running at a time, one per checkout:</b> a checkout session starts one subscription, and a payment that
/// would start or revive one beside another that's running is refused (<see cref="LedgerResult.Refused"/>), so a double
/// click on Pay, two checkouts paid at once or a late renewal of an ended one can't leave two running.</item>
/// <item><b>Started is said when a subscription starts or comes back,</b> not at each renewal, and ended only when nothing
/// else of the member's is running. Identity moves the plan back only while it's still that subscription's plan, so an
/// admin's change in between stands.</item>
/// <item><b>Refunds and failed payments:</b> a refund is recorded on its receipt, and ends the subscription when it was
/// the payment for the period it is in, in full, and queues it to be stopped at the provider (<see cref="ProviderStop"/>);
/// a failed renewal is noted and the member told, and the subscription runs
/// on until the provider gives up or its grace ends. Either tells the member (<see cref="BillingNoticeIntegrationEvent"/>).</item>
/// <item><b>Receipts carry the price paid:</b> the provider's amount, else the subscription's own (kept from its checkout),
/// so a renewal that doesn't state it still records the right amount and currency.</item>
/// </list>
/// </summary>
public sealed partial class SubscriptionLedger(FinancialsContext db, IIntegrationEventOutbox outbox, TimeProvider time, ILogger<SubscriptionLedger> logger)
{
    public Task<LedgerResult> ApplyAsync(string provider, PaymentEvent e, CancellationToken ct) => ApplyAsync(provider, e, buyer: null, ct);

    /// <param name="buyer">Who a first payment starts a subscription for, when the caller has checked that itself (a
    /// store purchase); null for a webhook, whose first payment must name a checkout.</param>
    public async Task<LedgerResult> ApplyAsync(string provider, PaymentEvent e, Buyer? buyer, CancellationToken ct)
    {
        if (await db.ProcessedPaymentEvents.AnyAsync(p => p.Provider == provider && p.EventId == e.Id, ct))
        {
            return LedgerResult.Duplicate;
        }
        var now = time.GetUtcNow();
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(s => s.Provider == provider && s.ProviderSubscriptionId == e.SubscriptionId, ct);

        switch (e.Kind)
        {
            case PaymentEventKind.Paid:
                // A new subscription, or an ended one paid again: either is announced as started; a renewal isn't.
                var starting = subscription is null || subscription.Status == SubscriptionStatus.Ended;
                if (subscription is null)
                {
                    CheckoutSession? session = null;
                    if (buyer is null)
                    {
                        if (e.SessionId is not { } id || (session = await db.CheckoutSessions.FindAsync([id], ct)) is null || session.Provider != provider)
                        {
                            return LedgerResult.Unknown;
                        }
                        if (session.CompletedAtUtc is not null)
                        {
                            return Refuse(e, session.UserId, "its checkout was already paid");
                        }
                        buyer = Buyer.Of(session);
                    }
                    if (await RunningAsync(buyer.UserId, except: null, ct))
                    {
                        return Refuse(e, buyer.UserId, "another subscription is running");
                    }
                    session?.CompletedAtUtc = now.UtcDateTime;
                    subscription = Start(provider, e, buyer, now);
                    db.Subscriptions.Add(subscription);
                }
                else if (subscription.Status == SubscriptionStatus.Ended && await RunningAsync(subscription.UserId, subscription.Id, ct))
                {
                    return Refuse(e, subscription.UserId, "it ended and another subscription is running");
                }
                await PaidAsync(subscription, e, starting, now, ct);
                break;
            case PaymentEventKind.CancelScheduled or PaymentEventKind.Resumed when subscription is not null:
                subscription.CancelAtPeriodEnd = e.Kind == PaymentEventKind.CancelScheduled;
                subscription.UpdatedAtUtc = now.UtcDateTime;
                break;
            case PaymentEventKind.Ended when subscription is not null:
                await EndAsync(subscription, now, ct);
                break;
            case PaymentEventKind.PaymentFailed when subscription is not null:
                // Told once per failure: the provider says it again at each retry. Not one that happened before the
                // latest payment went through: webhooks arrive out of order, and that failure is over.
                if (subscription.Status == SubscriptionStatus.Active && subscription.PaymentFailedAtUtc is null
                    && !await PaidSinceAsync(subscription, e.OccurredAtUtc, ct))
                {
                    subscription.PaymentFailedAtUtc = now.UtcDateTime;
                    subscription.UpdatedAtUtc = now.UtcDateTime;
                    outbox.Add(new BillingNoticeIntegrationEvent(subscription.UserId, BillingNotices.PaymentFailed, subscription.Plan,
                        new DateTimeOffset(subscription.CurrentPeriodEndUtc, TimeSpan.Zero)));
                }
                break;
            case PaymentEventKind.Refunded:
                if (await RefundAsync(provider, e, now, ct) is { } notHere)
                {
                    return notHere;
                }
                break;
            case PaymentEventKind.ByHand:
                NeedsHandling(logger,
                    provider, e.PaymentId, e.Id);
                break;
            case PaymentEventKind.CancelScheduled or PaymentEventKind.Resumed or PaymentEventKind.Ended or PaymentEventKind.PaymentFailed:
                return LedgerResult.NotHere;
            default:
                return LedgerResult.Unknown;
        }

        db.ProcessedPaymentEvents.Add(new ProcessedPaymentEvent { Provider = provider, EventId = e.Id, ProcessedAtUtc = now.UtcDateTime });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            // Two payments starting subscriptions for one user at once: the database's one-running index caught the
            // second, past RunningAsync's check. Anything else is the same event delivered twice at once.
            return pg.ConstraintName == FinancialsContext.OneRunningSubscription
                ? Refuse(e, subscription?.UserId ?? "", "another subscription started at the same moment")
                : LedgerResult.Duplicate;
        }
        await outbox.PublishAddedAsync(ct);
        EventApplied(logger, e.Id, e.Kind, e.SubscriptionId);
        return LedgerResult.Applied;
    }

    /// <summary>
    /// Ends a subscription and says so when nothing else pays for the member's plan; the caller saves and publishes.
    /// </summary>
    public async Task EndAsync(Subscription subscription, DateTimeOffset now, CancellationToken ct)
    {
        if (subscription.Status == SubscriptionStatus.Ended)
        {
            return;
        }
        subscription.Status = SubscriptionStatus.Ended;
        subscription.EndedAtUtc = now.UtcDateTime;
        subscription.UpdatedAtUtc = now.UtcDateTime;
        if (!await RunningAsync(subscription.UserId, subscription.Id, ct))
        {
            outbox.Add(new SubscriptionEndedIntegrationEvent(subscription.UserId, subscription.Plan, now, subscription.Id));
        }
    }

    /// <summary>
    /// Records a refund on its receipt, and ends the subscription when the money for the period it is in went back in
    /// full: the member no longer pays for the plan, so they don't keep it. A partial refund, or one of an earlier
    /// period's payment, changes the books only. Returns <see cref="LedgerResult.NotHere"/> for a payment the app has no
    /// receipt of (its account was deleted, or it was never applied), else null.
    /// </summary>
    private async Task<LedgerResult?> RefundAsync(string provider, PaymentEvent e, DateTimeOffset now, CancellationToken ct)
    {
        if (e.PaymentId is not { } payment
            || await db.Receipts.SingleOrDefaultAsync(r => r.Provider == provider && r.ProviderPaymentId == payment, ct) is not { } receipt)
        {
            return LedgerResult.NotHere;
        }
        var before = receipt.RefundedAmount;
        if (!e.FullRefund && e.Amount is null)
        {
            PartialRefundUnreadable(logger,
                provider, payment, e.Id);
        }
        receipt.RefundedAmount = Refunded(receipt.Amount, before, e.Amount, e.FullRefund);
        if (receipt.RefundedAmount > before)
        {
            receipt.RefundedAtUtc ??= now.UtcDateTime;
            outbox.Add(new BillingNoticeIntegrationEvent(receipt.UserId, BillingNotices.Refunded, receipt.Plan, null, receipt.RefundedAmount - before, receipt.Currency));
        }

        if (receipt.RefundedAmount >= receipt.Amount && await db.Subscriptions.FindAsync([receipt.SubscriptionId], ct) is { } subscription
            && PaysForCurrentPeriod(receipt, subscription))
        {
            await EndAsync(subscription, now, ct);
            // The provider may still have it running, and would charge again at renewal: stopped there next, with
            // retries (a call to another system, which the ledger, being database work, doesn't make itself).
            db.ProviderStops.Add(Services.ProviderStopper.For(subscription, "refunded", now.UtcDateTime));
        }
        return null;
    }

    /// <summary>
    /// Whether a payment for the subscription was recorded after <paramref name="sinceUtc"/>; false when the time isn't known.
    /// </summary>
    private async Task<bool> PaidSinceAsync(Subscription subscription, DateTime? sinceUtc, CancellationToken ct) =>
        sinceUtc is { } since && await db.Receipts.AnyAsync(r => r.SubscriptionId == subscription.Id && r.PaidAtUtc > since, ct);

    /// <summary>
    /// What a receipt has had refunded after a provider's word on it: all of it for a full refund, else the amount the
    /// provider gives (its running total), never more than was paid and never less than was already recorded. A partial
    /// refund with no amount changes nothing: taking it for the whole payment would end a plan that is still paid for.
    /// </summary>
    internal static decimal Refunded(decimal paid, decimal already, decimal? reported, bool full) =>
        full ? paid : Math.Clamp(reported ?? already, already, paid);

    /// <summary>
    /// Whether a receipt is the payment the subscription's running period rests on: an active subscription whose period
    /// ends where this payment left it.
    /// </summary>
    internal static bool PaysForCurrentPeriod(PaymentReceipt receipt, Subscription subscription) =>
        subscription.Status == SubscriptionStatus.Active && receipt.PeriodEndUtc >= subscription.CurrentPeriodEndUtc;

    private Task<bool> RunningAsync(string userId, Guid? except, CancellationToken ct) =>
        db.Subscriptions.AnyAsync(s => s.UserId == userId && s.Id != except && s.Status == SubscriptionStatus.Active, ct);

    private LedgerResult Refuse(PaymentEvent e, string userId, string why)
    {
        EventRefused(logger, e.Id, userId, why);
        return LedgerResult.Refused;
    }

    /// <summary>
    /// The subscription a first payment starts, at the buyer's plan, interval and price, with nothing paid yet: that
    /// payment's <see cref="PaidThrough"/> gives it its first period.
    /// </summary>
    internal static Subscription Start(string provider, PaymentEvent e, Buyer buyer, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            UserId = buyer.UserId,
            Provider = provider,
            ProviderSubscriptionId = e.SubscriptionId,
            Plan = buyer.Plan,
            Interval = buyer.Interval,
            Amount = buyer.Amount,
            Currency = buyer.Currency,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndUtc = now.UtcDateTime,
            CreatedAtUtc = now.UtcDateTime,
            UpdatedAtUtc = now.UtcDateTime
        };

    /// <summary>
    /// Where a payment leaves the paid period: the provider's date when it gives one, else one interval on from the
    /// period's end (from now, once it's past: a lapsed subscription paid again starts afresh). A payment never shortens
    /// what was already paid.
    /// </summary>
    internal static DateTime PaidThrough(DateTime periodEndUtc, DateTime? providerEndUtc, string interval, DateTime nowUtc) =>
        Max(periodEndUtc, providerEndUtc ?? PlanPrices.PeriodEnd(Max(periodEndUtc, nowUtc), interval));

    /// <summary>
    /// Extends the paid period and keeps a receipt; a subscription <paramref name="starting"/> (new, or back after ending)
    /// is also announced, so the plan moves to its own.
    /// </summary>
    private async Task PaidAsync(Subscription subscription, PaymentEvent e, bool starting, DateTimeOffset now, CancellationToken ct)
    {
        subscription.CurrentPeriodEndUtc = PaidThrough(subscription.CurrentPeriodEndUtc, e.PeriodEndUtc, subscription.Interval, now.UtcDateTime);
        subscription.Status = SubscriptionStatus.Active;
        subscription.EndedAtUtc = null;
        subscription.PaymentFailedAtUtc = null;
        subscription.UpdatedAtUtc = now.UtcDateTime;

        var paymentId = e.PaymentId ?? e.Id;
        if (!await db.Receipts.AnyAsync(r => r.Provider == subscription.Provider && r.ProviderPaymentId == paymentId, ct))
        {
            db.Receipts.Add(new PaymentReceipt
            {
                Id = Guid.CreateVersion7(),
                UserId = subscription.UserId,
                SubscriptionId = subscription.Id,
                Provider = subscription.Provider,
                ProviderPaymentId = paymentId,
                Plan = subscription.Plan,
                Interval = subscription.Interval,
                Amount = e.Amount ?? subscription.Amount,
                Currency = e.Currency ?? subscription.Currency,
                PaidAtUtc = now.UtcDateTime,
                PeriodEndUtc = subscription.CurrentPeriodEndUtc
            });
        }

        if (starting)
        {
            outbox.Add(new SubscriptionStartedIntegrationEvent(subscription.UserId, subscription.Plan, now, subscription.Id));
        }
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    [LoggerMessage(Level = LogLevel.Error, Message = "{Provider} reported a refund or a dispute on charge {Charge} (event {Event}), which the app can't tie to a receipt: find the member at the provider and end or keep their plan by hand")]
    private static partial void NeedsHandling(ILogger logger, string provider, string? charge, string @event);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment event {Event} ({Kind}) applied to subscription {Subscription}")]
    private static partial void EventApplied(ILogger logger, string @event, PaymentEventKind kind, string subscription);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Provider} reported a partial refund of payment {Payment} (event {Event}) without an amount the app can read: nothing was recorded; look it up at the provider")]
    private static partial void PartialRefundUnreadable(ILogger logger, string provider, string payment, string @event);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payment event {Event} for {UserId} refused ({Why}); the provider took the payment, so refund it there")]
    private static partial void EventRefused(ILogger logger, string @event, string userId, string why);
}
