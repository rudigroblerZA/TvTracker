namespace TvTracker.UI.Services;

// Buying a plan through the app store the app came from. The phone app implements it once per store (Google Play, the
// App Store, the Microsoft Store); the web app, which sells through a payment provider's checkout instead, has none.

/// <summary>
/// The store's billing, as the plan page uses it: what it sells, buying one, and what this store account already owns.
/// A purchase is only the store's word to the app; the plan moves when Financials has checked it with the store
/// (<c>FinancialsClient.ClaimStorePurchaseAsync</c>).
/// </summary>
public interface IBillingService
{
    /// <summary>
    /// Which store this is, as Financials names it (<c>StoreProducts.Stores</c>); null where there is none.
    /// </summary>
    string? Store { get; }

    bool IsInitialized { get; }

    /// <summary>
    /// Connects to the store. False when it can't be reached or purchases are switched off on this device.
    /// </summary>
    Task<bool> InitializeAsync();

    /// <summary>
    /// The plans the store has for sale (<c>StoreProducts.All</c>), each at the price it charges this person; one the
    /// store doesn't have is left out.
    /// </summary>
    Task<IReadOnlyList<BillingProduct>> GetProductsAsync();

    /// <summary>
    /// Opens the store's purchase sheet and waits for the person to finish with it.
    /// </summary>
    /// <param name="accountTag">Whose purchase it is, as Financials gave it (<c>PlanPrices.StoreAccount</c>).</param>
    Task<BillingResult> PurchaseAsync(string productId, string? accountTag);

    /// <summary>
    /// What this store account owns now: after a new phone or a reinstall, or a purchase the app didn't get to report.
    /// </summary>
    Task<IReadOnlyList<BillingPurchase>> RestorePurchasesAsync();
}

/// <param name="Price">As the store shows it, in the buyer's currency ("R 54,99").</param>
public sealed record BillingProduct(string Id, string Price);

/// <param name="Token">What Financials checks with the store: Google Play's purchase token.</param>
public sealed record BillingPurchase(string ProductId, string Token);

/// <summary>
/// How a purchase went: bought (<see cref="Purchase"/>), waiting on a slow payment (<see cref="Pending"/>), closed
/// without buying (<see cref="Cancelled"/>), or failed (<see cref="Error"/>, in words for the person).
/// </summary>
public sealed record BillingResult(BillingPurchase? Purchase = null, bool Pending = false, bool Cancelled = false, string? Error = null)
{
    public static BillingResult Failed(string error) => new(Error: error);
}

/// <summary>
/// No store: the web app, and a build of the phone app for a platform without one.
/// </summary>
public sealed class NoBilling : IBillingService
{
    public string? Store => null;
    public bool IsInitialized => false;
    public Task<bool> InitializeAsync() => Task.FromResult(false);
    public Task<IReadOnlyList<BillingProduct>> GetProductsAsync() => Task.FromResult<IReadOnlyList<BillingProduct>>([]);
    public Task<BillingResult> PurchaseAsync(string productId, string? accountTag) => Task.FromResult(BillingResult.Failed("There is no store here."));
    public Task<IReadOnlyList<BillingPurchase>> RestorePurchasesAsync() => Task.FromResult<IReadOnlyList<BillingPurchase>>([]);
}
