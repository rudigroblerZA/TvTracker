using Microsoft.Extensions.Logging;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Services;

namespace TvTracker.Mobile.Services.Billing;

/// <summary>
/// What every store's billing has in common, after the .NET MAUI billing sample (dotnet/maui-samples, BillingService):
/// connect once, never let a store's failure reach the page as an exception, and say in the log what happened. Each
/// platform's <c>BillingService</c> (one file per store, compiled for its target alone) does the store's own part.
/// <para>
/// The catalog is the same in every store: <see cref="StoreProducts.All"/>, one auto-renewing subscription per plan and
/// term. Nothing here grants a plan: a purchase goes to Financials, which checks it with the store.
/// </para>
/// </summary>
public abstract partial class BaseBillingService(ILogger logger) : IBillingService
{
    /// <summary>
    /// The connection being made, so that two callers at once make one.
    /// </summary>
    private Task<bool>? connecting;

    protected ILogger Logger { get; } = logger;

    public abstract string? Store { get; }

    private bool connected;

    /// <summary>The store's name, to start a sentence with ("The App Store").</summary>
    private string StoreName => StoreProducts.StoreName(Store) is var name ? char.ToUpperInvariant(name[0]) + name[1..] : "";

    public Task<bool> InitializeAsync() => connected ? Task.FromResult(true) : connecting ??= ConnectAsync();

    private async Task<bool> ConnectAsync()
    {
        try
        {
            connected = await InitializePlatformAsync();
        }
        catch (Exception ex)
        {
            Failed(Logger, ex, "connecting to", Store);
        }
        finally
        {
            connecting = null;
        }
        return connected;
    }

    public Task<IReadOnlyList<BillingProduct>> GetProductsAsync() =>
        AskStoreAsync<IReadOnlyList<BillingProduct>>("reading the products of", () => GetPlatformProductsAsync(StoreProducts.All), _ => []);

    public Task<BillingResult> PurchaseAsync(string productId, string? accountTag) =>
        AskStoreAsync("buying from", () => PurchasePlatformProductAsync(productId, accountTag), reached => BillingResult.Failed(reached
            ? "The purchase didn't go through. Try again in a moment."
            : $"{StoreName} can't be reached right now. Try again in a moment."));

    public Task<IReadOnlyList<BillingPurchase>> RestorePurchasesAsync() =>
        AskStoreAsync<IReadOnlyList<BillingPurchase>>("restoring purchases from", RestorePlatformPurchasesAsync, _ => []);

    /// <summary>
    /// Connects, then asks the store. A store that can't be reached, or whose call fails (logged), gives
    /// <paramref name="instead"/>, which is told whether the store was reached.
    /// </summary>
    private async Task<T> AskStoreAsync<T>(string doing, Func<Task<T>> ask, Func<bool, T> instead)
    {
        if (!await InitializeAsync())
        {
            return instead(false);
        }
        try
        {
            return await ask();
        }
        catch (Exception ex)
        {
            Failed(Logger, ex, doing, Store);
            return instead(true);
        }
    }

    /// <summary>
    /// Connects to the store; false when it can't be used on this device.
    /// </summary>
    protected abstract Task<bool> InitializePlatformAsync();

    /// <summary>
    /// The store's own details of those of <paramref name="productIds"/> it sells.
    /// </summary>
    protected abstract Task<IReadOnlyList<BillingProduct>> GetPlatformProductsAsync(IReadOnlyList<string> productIds);

    /// <summary>
    /// Shows the store's purchase sheet and waits for its outcome.
    /// </summary>
    protected abstract Task<BillingResult> PurchasePlatformProductAsync(string productId, string? accountTag);

    protected abstract Task<IReadOnlyList<BillingPurchase>> RestorePlatformPurchasesAsync();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing: {Doing} {Store} failed")]
    private static partial void Failed(ILogger logger, Exception exception, string doing, string? store);
}
