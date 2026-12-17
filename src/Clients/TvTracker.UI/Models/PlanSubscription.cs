namespace TvTracker.UI.Models;

/// <param name="ManageUrl">The provider's page for it: the test provider's renews or ends it, Stripe's customer portal
/// manages the card and invoices.</param>
/// <param name="AtStore">Bought in an app store: cancelled and resumed there, not here.</param>
public record PlanSubscription(string Plan, string Interval, bool Active, bool CancelAtPeriodEnd, DateTime CurrentPeriodEndUtc, DateTime? EndedAtUtc,
    string Provider, string? ManageUrl, DateTime? PaymentFailedAtUtc = null, bool AtStore = false);
