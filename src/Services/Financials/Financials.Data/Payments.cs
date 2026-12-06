namespace Financials.Data;

// What the payment providers sold and were paid: checkouts, subscriptions, receipts, the provider events already
// applied, and what an admin set for payments.

/// <summary>
/// What an admin has set for payments on the Financials page (<c>PaymentSettingsApi</c>): the provider
/// that sells, and Stripe's keys. One row; a field left null falls back to configuration (<c>Payments:*</c>).
/// </summary>
public class PaymentSettings
{
    public const int OnlyId = 1;

    public const int UpdatedByLength = 128;
    public const int PortalUrlLength = 512;

    public int Id { get; set; }

    /// <summary>
    /// Null follows configuration; "" sells nothing; else the provider's name.
    /// </summary>
    public string? Provider { get; set; }

    /// <summary>
    /// Encrypted (<c>SettingsCipher</c>); null follows configuration.
    /// </summary>
    public string? StripeSecretKey { get; set; }

    /// <summary>
    /// Encrypted; null follows configuration.
    /// </summary>
    public string? StripeWebhookSecret { get; set; }

    public string? StripePortalUrl { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// The admin who last saved them (a username).
    /// </summary>
    public string? UpdatedBy { get; set; }

    /// <summary>
    /// That admin's id, so their name can be taken off when their account is deleted. Null on a row saved before this
    /// was kept.
    /// </summary>
    public string? UpdatedById { get; set; }
}

/// <summary>
/// A checkout someone started: which plan and price, for whom. The provider's checkout refers back to it, so a payment
/// is credited to the user who started it rather than to anyone a webhook names.
/// </summary>
public class CheckoutSession
{
    public Guid Id { get; set; }
    public required string UserId { get; set; }
    public required string Provider { get; set; }
    public required string Plan { get; set; }
    public required string Interval { get; set; }
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>
/// A paid plan at a provider. Active until the period it's paid for ends: renewed by a payment, ended by the provider
/// or, when no word comes, by <c>SubscriptionLapse</c> after a grace period.
/// </summary>
public class Subscription
{
    public Guid Id { get; set; }
    public required string UserId { get; set; }
    public required string Provider { get; set; }

    /// <summary>
    /// The provider's id for it; unique per provider.
    /// </summary>
    public required string ProviderSubscriptionId { get; set; }

    public required string Plan { get; set; }
    public required string Interval { get; set; }

    /// <summary>
    /// The price per period, from its checkout: a renewal's receipt when the provider's event doesn't state one.
    /// </summary>
    public decimal Amount { get; set; }

    public string Currency { get; set; } = "USD";

    public SubscriptionStatus Status { get; set; }
    public DateTime CurrentPeriodEndUtc { get; set; }

    /// <summary>
    /// Cancelled, so it ends at <see cref="CurrentPeriodEndUtc"/> instead of renewing.
    /// </summary>
    public bool CancelAtPeriodEnd { get; set; }

    /// <summary>
    /// When the provider said a renewal payment failed; cleared by the next payment that goes through. The plan page
    /// says so while it's set. The subscription itself runs on until the provider gives up or the period's grace ends.
    /// </summary>
    public DateTime? PaymentFailedAtUtc { get; set; }

    /// <summary>
    /// The period end the member was last reminded of, so each renewal is announced once.
    /// </summary>
    public DateTime? RenewalRemindedForUtc { get; set; }

    /// <summary>
    /// The period end the member was told of well ahead (the earlier of a yearly plan's two reminders), so that one is
    /// sent once per renewal too.
    /// </summary>
    public DateTime? EarlyRenewalRemindedForUtc { get; set; }

    /// <summary>
    /// When the member was last reminded that a monthly plan is still running; null until the first reminder, which
    /// counts from <see cref="CreatedAtUtc"/>.
    /// </summary>
    public DateTime? ContinuingRemindedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
}

public enum SubscriptionStatus
{
    Active,
    Ended
}

/// <summary>
/// A payment, the user's receipt (in their data export).
/// </summary>
public class PaymentReceipt
{
    public Guid Id { get; set; }
    public required string UserId { get; set; }
    public Guid SubscriptionId { get; set; }
    public required string Provider { get; set; }
    public required string ProviderPaymentId { get; set; }
    public required string Plan { get; set; }
    public required string Interval { get; set; }
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    public DateTime PaidAtUtc { get; set; }
    public DateTime PeriodEndUtc { get; set; }

    /// <summary>
    /// How much of it went back to the buyer, in the receipt's currency; all of it for a full refund. The books count
    /// the receipt less this.
    /// </summary>
    public decimal RefundedAmount { get; set; }

    public DateTime? RefundedAtUtc { get; set; }
}

/// <summary>
/// A provider's webhook event already applied: providers resend, and a payment must count once.
/// </summary>
public class ProcessedPaymentEvent
{
    public required string Provider { get; set; }
    public required string EventId { get; set; }
    public DateTime ProcessedAtUtc { get; set; }
}

/// <summary>
/// A subscription to stop at its provider, kept until the provider has done it: the app ended it (its payment was
/// refunded in full, or its account was deleted) and the provider would otherwise renew it and charge again. Written
/// in the same save as what ended it, and worked through by <c>ProviderStopper</c>, which tries again after a failure.
/// It names no member: only the provider's own id for the subscription, and only until it is stopped.
/// </summary>
public class ProviderStop
{
    public Guid Id { get; set; }
    public required string Provider { get; set; }
    public required string ProviderSubscriptionId { get; set; }

    /// <summary>
    /// Why, for whoever reads the log: "refunded", "account deleted".
    /// </summary>
    public required string Reason { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public string? LastError { get; set; }
}
