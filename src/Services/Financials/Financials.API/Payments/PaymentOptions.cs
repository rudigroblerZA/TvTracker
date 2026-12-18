using TvTracker.IntegrationEvents;

namespace Financials.API.Payments;

/// <summary>
/// Payments (<c>Payments:*</c>): which provider sells plans, at what prices, and where the buyer comes back to.
/// </summary>
public sealed class PaymentOptions
{
    /// <summary>
    /// The provider new checkouts go to (a registered <see cref="IPaymentProvider.Name"/>); none means plans can't be
    /// bought. Webhooks are accepted from every registered provider, so subscriptions bought before a switch carry on.
    /// </summary>
    public string? Provider { get; set; }

    /// <summary>
    /// Where the buyer lands after a checkout: the web app's plan page (absolute for Stripe; the test provider's is
    /// relative). Set by the
    /// server, never taken from a request, so a checkout can't be used to send someone to another site.
    /// </summary>
    public string? ReturnUrl { get; set; }

    /// <summary>
    /// Days a subscription stays active past its paid period while no renewal or ending has arrived (a late or lost
    /// webhook), before <see cref="Services.SubscriptionLapse"/> ends it.
    /// </summary>
    public int GraceDays { get; set; } = 3;

    /// <summary>
    /// How many days before a yearly plan renews its member is reminded (their inbox, and by email): time to cancel
    /// before a year's charge. 0 sends none, and no earlier one either.
    /// </summary>
    public int RenewalReminderDays { get; set; } = 14;

    /// <summary>
    /// How many days before a yearly plan renews its member is told a first time, ahead of the reminder above: the UK's
    /// subscription rules (from 2027) want an earlier reminder as well before a renewal onto a year. Sent only when it
    /// is more than <see cref="RenewalReminderDays"/>, and only while that reminder is on; 0 sends none.
    /// </summary>
    public int EarlyRenewalReminderDays { get; set; } = 42;

    /// <summary>
    /// How often, in months, the member of a monthly plan is reminded that it is still running and what it costs: the
    /// same rules want that every six months on a plan that renews monthly. 0 sends none.
    /// </summary>
    public int ContinuingReminderMonths { get; set; } = 6;

    /// <summary>
    /// Prices by region; <c>*</c> applies everywhere else. Empty means <see cref="PlanPrices.Default"/>.
    /// </summary>
    public List<RegionPrices> Prices { get; set; } = [];

    public TestProviderOptions Test { get; set; } = new();

    public StripeOptions Stripe { get; set; } = new();

    public PolarOptions Polar { get; set; } = new();

    /// <summary>
    /// For plans the Android app sells through Google Play: not a provider that sells on the web, so it is never
    /// <see cref="Provider"/>.
    /// </summary>
    public GooglePlayOptions GooglePlay { get; set; } = new();

    /// <summary>
    /// These options again, for changing some of them: every setting comes along, one added later too.
    /// </summary>
    internal PaymentOptions Copy() => (PaymentOptions)MemberwiseClone();
}

/// <summary>
/// The development stand-in for a provider (<see cref="TestPaymentProvider"/>): its checkout is the web app's
/// <c>/dev/payments</c>, which signs its webhooks with the shared secret.
/// </summary>
public sealed class TestProviderOptions
{
    public string? WebhookSecret { get; set; }
}

/// <param name="Region">A profile region (two letters), or <c>*</c>.</param>
public sealed record RegionPrices(string Region, string Currency, decimal PlusMonth, decimal PlusYear, decimal FamilyMonth, decimal FamilyYear)
{
    public RegionPrices() : this("*", "USD", 0, 0, 0, 0)
    {
    }

    public decimal For(string plan, string interval) => (plan, interval) switch
    {
        (Plans.Plus, PlanPrices.Month) => PlusMonth,
        (Plans.Plus, PlanPrices.Year) => PlusYear,
        (Plans.Family, PlanPrices.Month) => FamilyMonth,
        (Plans.Family, PlanPrices.Year) => FamilyYear,
        _ => throw new ArgumentException($"No price for {plan} by the {interval}.")
    };
}

/// <summary>
/// What a plan costs where. Prices are configuration (<see cref="PaymentOptions.Prices"/>); a real provider's own
/// price list must match them, since the checkout is made for the amount here.
/// </summary>
public static class PlanPrices
{
    // The same words a store's product ids are made of, which a store purchase is priced by.
    public const string Month = StoreProducts.Month;
    public const string Year = StoreProducts.Year;
    public static readonly string[] Intervals = [Month, Year];

    /// <summary>
    /// Plus $2.99 and Family $4.99 a month, a year for ten months' price.
    /// </summary>
    public static readonly RegionPrices Default = new("*", "USD", 2.99m, 29.99m, 4.99m, 49.99m);

    public static bool Sold(string plan) => plan is Plans.Plus or Plans.Family;

    /// <summary>
    /// The prices for a profile's region: its own row, else <c>*</c>, else <see cref="Default"/>.
    /// </summary>
    public static RegionPrices For(string? region, IReadOnlyList<RegionPrices> configured) =>
        configured.FirstOrDefault(p => string.Equals(p.Region, region, StringComparison.OrdinalIgnoreCase))
        ?? configured.FirstOrDefault(p => p.Region == "*")
        ?? Default;

    /// <summary>
    /// When a period bought now ends.
    /// </summary>
    public static DateTime PeriodEnd(DateTime fromUtc, string interval) => interval == Year ? fromUtc.AddYears(1) : fromUtc.AddMonths(1);
}
