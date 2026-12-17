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

    public bool IsInitialized { get; private set; }

    private string StoreName => char.ToUpperInvariant(StoreProducts.StoreName(Store)[0]) + StoreProducts.StoreName(Store)[1..];

    public Task<bool> InitializeAsync() => IsInitialized ? Task.FromResult(true) : connecting ??= ConnectAsync();

    private async Task<bool> ConnectAsync()
    {
        try
        {
            IsInitialized = await InitializePlatformAsync();
        }
        catch (Exception ex)
        {
            Failed(Logger, ex, "connecting to", Store);
        }
        finally
        {
            connecting = null;
        }
        return IsInitialized;
    }

    public async Task<IReadOnlyList<BillingProduct>> GetProductsAsync()
    {
        if (!await InitializeAsync())
        {
            return [];
        }
        try
        {
            return await GetPlatformProductsAsync(StoreProducts.All);
        }
        catch (Exception ex)
        {
            Failed(Logger, ex, "reading the products of", Store);
            return [];
        }
    }

    public async Task<BillingResult> PurchaseAsync(string productId, string? accountTag)
    {
        if (!await InitializeAsync())
        {
            return BillingResult.Failed($"{StoreName} can't be reached right now. Try again in a moment.");
        }
        try
        {
            return await PurchasePlatformProductAsync(productId, accountTag);
        }
        catch (Exception ex)
        {
            Failed(Logger, ex, "buying from", Store);
            return BillingResult.Failed("The purchase didn't go through. Try again in a moment.");
        }
    }

    public async Task<IReadOnlyList<BillingPurchase>> RestorePurchasesAsync()
    {
        if (!await InitializeAsync())
        {
            return [];
        }
        try
        {
            return await RestorePlatformPurchasesAsync();
        }
        catch (Exception ex)
        {
            Failed(Logger, ex, "restoring purchases from", Store);
            return [];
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
