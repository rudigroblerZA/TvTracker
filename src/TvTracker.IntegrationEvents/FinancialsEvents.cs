using TvTracker.EventBus;

namespace TvTracker.IntegrationEvents;

// Published by Financials.API, which sells the plans. Identity.API owns each member's plan and applies these.

/// <summary>
/// A subscription started, or came back after ending: the member has paid for <paramref name="Plan"/>. Not published at
/// each renewal.
/// </summary>
/// <param name="SubscriptionId">Which subscription, so its ending can be told from another's; null from publishers
/// that predate it.</param>
public record SubscriptionStartedIntegrationEvent(string UserId, string Plan, DateTimeOffset StartedAtUtc, Guid? SubscriptionId = null) : IntegrationEvent, IAboutMember;

/// <summary>
/// A subscription ended (cancelled, lapsed or stopped at the provider) and nothing else of the member's is running: they
/// no longer pay for <paramref name="Plan"/>.
/// </summary>
/// <param name="SubscriptionId">Which subscription ended; null from publishers that predate it.</param>
public record SubscriptionEndedIntegrationEvent(string UserId, string Plan, DateTimeOffset EndedAtUtc, Guid? SubscriptionId = null) : IntegrationEvent, IAboutMember;

/// <summary>
/// Something about a member's billing that they should be told: Notifications puts it in their inbox and emails it.
/// </summary>
/// <param name="Kind">One of <see cref="BillingNotices"/>.</param>
/// <param name="At">When it applies: the renewal date for <see cref="BillingNotices.RenewsSoon"/>, the day the plan is
/// kept until for <see cref="BillingNotices.PaymentFailed"/>; null for a refund.</param>
/// <param name="Amount">What will be charged, or what was refunded.</param>
public record BillingNoticeIntegrationEvent(string UserId, string Kind, string Plan, DateTimeOffset? At = null, decimal? Amount = null,
    string? Currency = null) : IntegrationEvent, IAboutMember;

public static class BillingNotices
{
    /// <summary>
    /// A renewal payment didn't go through; the provider tries again for a few days.
    /// </summary>
    public const string PaymentFailed = "payment-failed";

    /// <summary>
    /// A payment was refunded.
    /// </summary>
    public const string Refunded = "refunded";

    /// <summary>
    /// A yearly plan renews soon, and will be charged unless it's cancelled first.
    /// </summary>
    public const string RenewsSoon = "renews-soon";

    /// <summary>
    /// A monthly plan is still running: what it costs and when it is next charged, said every few months.
    /// </summary>
    public const string StillSubscribed = "still-subscribed";
}
