using System.Security.Cryptography;
using System.Text;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;

namespace Financials.API.Payments;

public enum StoreClaim
{
    /// <summary>
    /// The member's subscription is as Play has it.
    /// </summary>
    Applied,

    /// <summary>
    /// Bought, not yet paid (a slow payment method): nothing recorded until Play says it went through.
    /// </summary>
    Pending,

    /// <summary>
    /// Play has no purchase by that token.
    /// </summary>
    NotFound,

    /// <summary>
    /// A purchase that pays for nothing now (expired, on hold, paused).
    /// </summary>
    NotActive,

    /// <summary>
    /// A product that isn't one of the app's plans.
    /// </summary>
    UnknownProduct,

    /// <summary>
    /// Started by, or already recorded for, another account.
    /// </summary>
    SomeoneElses,

    /// <summary>
    /// The member has another subscription running; this one isn't acknowledged, so Play refunds it within three days.
    /// </summary>
    AlreadySubscribed
}

/// <summary>
/// Keeps the app's subscriptions in step with Google Play's. Play is always asked what a purchase is (the app's word, or
/// a notification's, is only which purchase to ask about), and what it answers is turned into the same events a
/// provider's webhook gives (<see cref="GooglePlayRules"/>) and applied by <see cref="SubscriptionLedger"/>: first
/// payment, renewals, cancel and resume, a failed renewal, the end, refunds.
/// <list type="bullet">
/// <item><b>Claimed by the member who bought it:</b> the app sends the purchase token signed in. A purchase that carries
/// another account's tag, or is already another member's, is refused.</item>
/// <item><b>Acknowledged once recorded,</b> not before: a purchase the app couldn't record is refunded by Play itself.</item>
/// <item><b>Kept in step</b> by Play's notifications where they are set up, and by <c>StoreSubscriptionRefresher</c>
/// asking again when a period ends.</item>
/// </list>
/// </summary>
public sealed partial class GooglePlayPurchases(FinancialsContext db, GooglePlayClient play, SubscriptionLedger ledger, IOptions<PaymentOptions> options,
    TimeProvider time, ILogger<GooglePlayPurchases> logger)
{
    private const string Provider = GooglePlayPaymentProvider.ProviderName;

    /// <summary>
    /// Records, or brings up to date, the purchase a signed-in member presents.
    /// </summary>
    public async Task<StoreClaim> ClaimAsync(string userId, string token, CancellationToken ct)
    {
        if (await play.GetAsync(token, ct) is not { } purchase)
        {
            return StoreClaim.NotFound;
        }
        if (StoreProducts.Parse(purchase.ProductId) is not var (plan, interval))
        {
            return StoreClaim.UnknownProduct;
        }
        var have = await FindAsync(token, ct);
        if (have is not null ? have.UserId != userId : purchase.AccountTag is { Length: > 0 } tag && tag != StoreProducts.AccountTag(userId))
        {
            return StoreClaim.SomeoneElses;
        }

        Guid? session = null;
        if (have is null)
        {
            if (purchase.State == PlayPurchase.Pending)
            {
                return StoreClaim.Pending;
            }
            if (!purchase.Entitles)
            {
                return StoreClaim.NotActive;
            }
            await EndReplacedAsync(userId, purchase.LinkedToken, ct);
            if (await db.Subscriptions.AnyAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Active, ct))
            {
                LeftForRefund(logger, userId);
                return StoreClaim.AlreadySubscribed;
            }
            // The ledger credits a first payment to whoever its checkout names: here, the member presenting the purchase.
            var prices = PlanPrices.For(null, options.Value.Prices);
            var checkout = new CheckoutSession
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                Provider = Provider,
                Plan = plan,
                Interval = interval,
                Amount = purchase.Amount ?? prices.For(plan, interval),
                Currency = purchase.Amount is null ? prices.Currency : purchase.Currency ?? prices.Currency,
                CreatedAtUtc = time.GetUtcNow().UtcDateTime
            };
            db.CheckoutSessions.Add(checkout);
            await db.SaveChangesAsync(ct);
            session = checkout.Id;
        }
        return await ApplyAsync(token, purchase, have, session, ct) ? StoreClaim.Applied : StoreClaim.AlreadySubscribed;
    }

    /// <summary>
    /// Asks Play about a subscription the app already has and applies what changed; a token the app doesn't know is left
    /// for the member's app to claim.
    /// </summary>
    public async Task SyncAsync(string token, CancellationToken ct)
    {
        if (await FindAsync(token, ct) is not { } have)
        {
            return;
        }
        if (await play.GetAsync(token, ct) is { } purchase)
        {
            await ApplyAsync(token, purchase, have, session: null, ct);
        }
        else if (have.Status == SubscriptionStatus.Active)
        {
            await ledger.ApplyAsync(Provider, new PaymentEvent(GooglePlayRules.EventId("ended"), PaymentEventKind.Ended, token), ct);
        }
    }

    /// <summary>
    /// A payment Play gave back (its voided-purchase notification): on the receipt, and the end of the subscription when
    /// it was the whole payment for the running period.
    /// </summary>
    public Task<LedgerResult> RefundedAsync(string token, string orderId, bool full, CancellationToken ct) =>
        ledger.ApplyAsync(Provider, new PaymentEvent($"refund:{orderId}", PaymentEventKind.Refunded, token, PaymentId: orderId, FullRefund: full), ct);

    private async Task<bool> ApplyAsync(string token, PlayPurchase purchase, Subscription? have, Guid? session, CancellationToken ct)
    {
        foreach (var e in GooglePlayRules.Changes(token, purchase, have, session))
        {
            var result = await ledger.ApplyAsync(Provider, e, ct);
            if (result != LedgerResult.Applied)
            {
                // Whatever the ledger had begun for an event it then turned down mustn't ride along with the next one.
                db.ChangeTracker.Clear();
            }
            if (e.Kind == PaymentEventKind.Paid && result is LedgerResult.Refused or LedgerResult.Unknown)
            {
                return false;
            }
        }
        if (purchase is { Entitles: true, Acknowledged: false, ProductId: { } product })
        {
            await play.AcknowledgeAsync(product, token, ct);
        }
        return true;
    }

    /// <summary>
    /// An upgrade or a purchase made again gets a new token that names the one it replaces: that one is over.
    /// </summary>
    private async Task EndReplacedAsync(string userId, string? linkedToken, CancellationToken ct)
    {
        if (linkedToken is { Length: > 0 } && await FindAsync(linkedToken, ct) is { Status: SubscriptionStatus.Active } replaced && replaced.UserId == userId)
        {
            await ledger.ApplyAsync(Provider, new PaymentEvent(GooglePlayRules.EventId("replaced"), PaymentEventKind.Ended, linkedToken), ct);
        }
    }

    private Task<Subscription?> FindAsync(string token, CancellationToken ct) =>
        db.Subscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Provider == Provider && s.ProviderSubscriptionId == token, ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{UserId} presented a Google Play purchase while another subscription of theirs is running: it wasn't recorded or acknowledged, so Play refunds it within three days")]
    private static partial void LeftForRefund(ILogger logger, string userId);
}

/// <summary>
/// What Play's account of a purchase means for the subscription the app has (or doesn't yet), as ledger events.
/// </summary>
public static class GooglePlayRules
{
    /// <summary>
    /// The events that bring <paramref name="have"/> to what <paramref name="purchase"/> says; none when they agree.
    /// <list type="bullet">
    /// <item><b>Paid</b> when the purchase entitles and the app has no running subscription for it, or Play's expiry is
    /// past the period the app has: a first payment or a renewal. Its id is Play's order, which each renewal has its
    /// own of, so asking twice counts a payment once.</item>
    /// <item><b>Cancel scheduled, or resumed,</b> when Play's auto-renew and the app's flag differ.</item>
    /// <item><b>Payment failed</b> while Play holds it in its grace period.</item>
    /// <item><b>Ended</b> when the purchase no longer entitles (expired, on hold, paused, revoked) and the app's still
    /// runs. A hold that recovers is paid again, which brings it back.</item>
    /// <item><b>Nothing</b> for a purchase still waiting on its payment.</item>
    /// </list>
    /// </summary>
    public static List<PaymentEvent> Changes(string token, PlayPurchase purchase, Subscription? have, Guid? session)
    {
        var events = new List<PaymentEvent>();
        var running = have is { Status: SubscriptionStatus.Active };
        if (purchase.Entitles)
        {
            // An order that names no id (Play gives one for every payment; this is belt and braces) is told apart by its period.
            var order = purchase.OrderId ?? $"{Hash(token)[..32]}:{purchase.ExpiryUtc:yyyyMMddHHmm}";
            if (!running || purchase.ExpiryUtc > have!.CurrentPeriodEndUtc)
            {
                events.Add(new PaymentEvent($"paid:{order}", PaymentEventKind.Paid, token, session, order, purchase.Amount, purchase.Currency, purchase.ExpiryUtc));
            }
            var cancelled = !purchase.AutoRenew;
            if (cancelled != (have?.CancelAtPeriodEnd ?? false))
            {
                events.Add(new PaymentEvent(EventId(cancelled ? "cancel" : "resume"), cancelled ? PaymentEventKind.CancelScheduled : PaymentEventKind.Resumed, token));
            }
            if (purchase.State == PlayPurchase.InGracePeriod)
            {
                events.Add(new PaymentEvent($"failed:{order}", PaymentEventKind.PaymentFailed, token));
            }
        }
        else if (running && purchase.State != PlayPurchase.Pending)
        {
            events.Add(new PaymentEvent(EventId("ended"), PaymentEventKind.Ended, token));
        }
        return events;
    }

    /// <summary>
    /// An id for an event Play gives none for. These are raised only when the app's state differs from Play's, which is
    /// what keeps them from applying twice.
    /// </summary>
    internal static string EventId(string kind) => $"{kind}:{Guid.CreateVersion7():N}";

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
