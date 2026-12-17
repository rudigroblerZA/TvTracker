using Microsoft.Extensions.Logging;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Services;
using Windows.Services.Store;
using WinRT.Interop;

namespace TvTracker.Mobile.Services.Billing;

/// <summary>
/// The Microsoft Store (<c>Windows.Services.Store</c>). The plans are subscription add-ons in Partner Center whose
/// product ids are those of <see cref="StoreProducts.All"/>; the Store gives each an id of its own, so they are found
/// among the app's add-ons by the product id (<c>InAppOfferToken</c>).
/// <list type="bullet">
/// <item><b>Only an app installed from the Store has one:</b> the unpackaged build this project makes for desktop testing
/// has no Store identity, so there this finds nothing to sell.</item>
/// <item><b>What Financials would check is the add-on's Store id,</b> against the Store's collections for the member.
/// Financials has no Microsoft Store check yet, so the plan page doesn't sell here until it has
/// (<c>PlanPrices.Stores</c>); this is the app's half, ready for it.</item>
/// </list>
/// </summary>
public sealed class BillingService(ILogger<BillingService> logger) : BaseBillingService(logger)
{
    private readonly Dictionary<string, StoreProduct> products = [];
    private StoreContext? store;

    public override string Store => StoreProducts.MicrosoftStore;

    protected override Task<bool> InitializePlatformAsync()
    {
        store = StoreContext.GetDefault();
        // A desktop app's purchase sheet needs a window to belong to (https://aka.ms/storecontext-for-desktop).
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is not { } window)
        {
            return Task.FromResult(false);
        }
        InitializeWithWindow.Initialize(store, WindowNative.GetWindowHandle(window));
        return Task.FromResult(true);
    }

    protected override async Task<IReadOnlyList<BillingProduct>> GetPlatformProductsAsync(IReadOnlyList<string> productIds)
    {
        // A subscription is a durable add-on whose SKU says it renews.
        var addOns = await store!.GetAssociatedStoreProductsAsync(["Durable"]);
        if (addOns.ExtendedError is { } error)
        {
            throw new InvalidOperationException("The Microsoft Store didn't list the app's add-ons.", error);
        }
        var found = new List<BillingProduct>();
        foreach (var product in addOns.Products.Values)
        {
            if (productIds.Contains(product.InAppOfferToken))
            {
                products[product.InAppOfferToken] = product;
                found.Add(new BillingProduct(product.InAppOfferToken,
                    product.Price.FormattedRecurrencePrice is { Length: > 0 } recurring ? recurring : product.Price.FormattedPrice));
            }
        }
        return found;
    }

    protected override async Task<BillingResult> PurchasePlatformProductAsync(string productId, string? accountTag)
    {
        if (!products.ContainsKey(productId))
        {
            await GetPlatformProductsAsync([productId]);
        }
        if (!products.TryGetValue(productId, out var product))
        {
            return BillingResult.Failed("The Microsoft Store doesn't have that plan for sale.");
        }
        // The Store ties a purchase to the Microsoft account signed in to it; it takes no tag of the app's.
        var result = await product.RequestPurchaseAsync();
        return result.Status switch
        {
            StorePurchaseStatus.Succeeded or StorePurchaseStatus.AlreadyPurchased => new BillingResult(new BillingPurchase(productId, product.StoreId)),
            StorePurchaseStatus.NotPurchased => new BillingResult(Cancelled: true),
            StorePurchaseStatus.NetworkError => BillingResult.Failed("The Microsoft Store can't be reached right now. Try again in a moment."),
            _ => BillingResult.Failed("The Microsoft Store couldn't complete the purchase.")
        };
    }

    protected override async Task<IReadOnlyList<BillingPurchase>> RestorePlatformPurchasesAsync()
    {
        if (products.Count == 0)
        {
            await GetPlatformProductsAsync(StoreProducts.All);
        }
        // A licence is for a SKU ("9NBLGGH4TNMP/000N"), whose first part is the add-on's Store id.
        var license = await store!.GetAppLicenseAsync();
        return [.. license.AddOnLicenses.Values
            .Where(l => l.IsActive)
            .Select(l => products.FirstOrDefault(p => l.SkuStoreId.StartsWith(p.Value.StoreId, StringComparison.OrdinalIgnoreCase)))
            .Where(p => p.Value is not null)
            .Select(p => new BillingPurchase(p.Key, p.Value.StoreId))];
    }
}
