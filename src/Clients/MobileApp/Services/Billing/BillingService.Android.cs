using Android.BillingClient.Api;
using Microsoft.Extensions.Logging;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Services;
using BillingResult = TvTracker.UI.Services.BillingResult;
using PlayResult = Android.BillingClient.Api.BillingResult;

namespace TvTracker.Mobile.Services.Billing;

/// <summary>
/// Google Play Billing (the Play Billing Library, through Xamarin.Android.Google.BillingClient). The plans are
/// subscriptions in the Play Console under the ids of <see cref="StoreProducts.All"/>, each with one base plan.
/// <list type="bullet">
/// <item><b>A purchase carries the member's tag</b> (obfuscated account id), so Financials can refuse one presented by
/// another account.</item>
/// <item><b>Its token is what Financials checks</b> with Play, and Financials acknowledges it: one that is never
/// recorded is refunded by Play after three days.</item>
/// <item><b>Restore</b> is what Play says this Google account owns now.</item>
/// </list>
/// </summary>
public sealed class BillingService(ILogger<BillingService> logger) : BaseBillingService(logger)
{
    private readonly Dictionary<string, ProductDetails> details = [];
    private BillingClient? client;

    /// <summary>
    /// The purchase the sheet is open for; Play answers through <see cref="PurchasesListener"/>, not the call that opened it.
    /// </summary>
    private (string ProductId, TaskCompletionSource<BillingResult> Done)? buying;

    public override string Store => StoreProducts.GooglePlay;

    protected override async Task<bool> InitializePlatformAsync()
    {
        client?.EndConnection();
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client = BillingClient.NewBuilder(Android.App.Application.Context)
            .SetListener(new PurchasesListener(this))
            .EnablePendingPurchases(PendingPurchasesParams.NewBuilder().EnableOneTimeProducts().Build())
            .EnableAutoServiceReconnection()
            .Build();
        client.StartConnection(new StateListener(connected));
        return await connected.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    protected override async Task<IReadOnlyList<BillingProduct>> GetPlatformProductsAsync(IReadOnlyList<string> productIds)
    {
        var query = QueryProductDetailsParams.NewBuilder()
            .SetProductList([.. productIds.Select(id => QueryProductDetailsParams.Product.NewBuilder().SetProductId(id).SetProductType(BillingClient.ProductType.Subs).Build())])
            .Build();
        var answered = new ProductDetailsListener();
        client!.QueryProductDetails(query, answered);
        var products = new List<BillingProduct>();
        foreach (var product in await answered.Products)
        {
            details[product.ProductId] = product;
            // What it costs once any introductory phase is over: the last pricing phase of the offer.
            if (Offer(product)?.PricingPhases.PricingPhaseList.LastOrDefault()?.FormattedPrice is { Length: > 0 } price)
            {
                products.Add(new BillingProduct(product.ProductId, price));
            }
        }
        return products;
    }

    /// <summary>
    /// The base plan as it is (no offer id), else whatever Play offers this buyer.
    /// </summary>
    private static ProductDetails.SubscriptionOfferDetails? Offer(ProductDetails product) =>
        product.GetSubscriptionOfferDetails() is { Count: > 0 } offers ? offers.FirstOrDefault(o => o.OfferId is null) ?? offers[0] : null;

    protected override async Task<BillingResult> PurchasePlatformProductAsync(string productId, string? accountTag)
    {
        if (!details.ContainsKey(productId))
        {
            await GetPlatformProductsAsync([productId]);
        }
        if (!details.TryGetValue(productId, out var product) || Offer(product) is not { } offer)
        {
            return BillingResult.Failed("Google Play doesn't have that plan for sale.");
        }
        if (Platform.CurrentActivity is not { } activity)
        {
            return BillingResult.Failed("The app isn't in front; open it and try again.");
        }
        var flow = BillingFlowParams.NewBuilder()
            .SetProductDetailsParamsList([BillingFlowParams.ProductDetailsParams.NewBuilder().SetProductDetails(product).SetOfferToken(offer.OfferToken).Build()]);
        if (accountTag is { Length: > 0 })
        {
            flow.SetObfuscatedAccountId(accountTag);
        }

        var done = new TaskCompletionSource<BillingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        buying = (productId, done);
        var launched = await MainThread.InvokeOnMainThreadAsync(() => client!.LaunchBillingFlow(activity, flow.Build()));
        if (launched.ResponseCode != BillingResponseCode.Ok)
        {
            buying = null;
            return Outcome(launched, null, productId);
        }
        return await done.Task;
    }

    protected override async Task<IReadOnlyList<BillingPurchase>> RestorePlatformPurchasesAsync()
    {
        var owned = await client!.QueryPurchasesAsync(QueryPurchasesParams.NewBuilder().SetProductType(BillingClient.ProductType.Subs).Build());
        if (owned.Result.ResponseCode != BillingResponseCode.Ok)
        {
            throw new InvalidOperationException($"Google Play answered {owned.Result.ResponseCode}: {owned.Result.DebugMessage}");
        }
        return [.. owned.Purchases
            .Where(p => p.PurchaseState == PurchaseState.Purchased && p.Products.Count > 0)
            .Select(p => new BillingPurchase(p.Products[0], p.PurchaseToken))];
    }

    /// <summary>
    /// Play's word on the sheet that was open. A purchase that arrives with no sheet open (a slow payment going through
    /// later) is found by the next restore, which the plan page does each time it opens.
    /// </summary>
    private void OnPurchasesUpdated(PlayResult result, IList<Purchase>? purchases)
    {
        if (buying is not var (productId, done))
        {
            return;
        }
        buying = null;
        done.TrySetResult(Outcome(result, purchases, productId));
    }

    private static BillingResult Outcome(PlayResult result, IList<Purchase>? purchases, string productId)
    {
        switch (result.ResponseCode)
        {
            case BillingResponseCode.Ok:
                var purchase = purchases?.FirstOrDefault(p => p.Products.Contains(productId)) ?? purchases?.FirstOrDefault();
                return purchase switch
                {
                    { PurchaseState: PurchaseState.Purchased } => new BillingResult(new BillingPurchase(productId, purchase.PurchaseToken)),
                    { PurchaseState: PurchaseState.Pending } => new BillingResult(Pending: true),
                    _ => BillingResult.Failed("Google Play didn't complete the purchase.")
                };
            case BillingResponseCode.UserCancelled:
                return new BillingResult(Cancelled: true);
            case BillingResponseCode.ItemAlreadyOwned:
                return BillingResult.Failed("This Google account already has that plan. Use Restore purchases.");
            case BillingResponseCode.NetworkError or BillingResponseCode.ServiceUnavailable or BillingResponseCode.ServiceDisconnected:
                return BillingResult.Failed("Google Play can't be reached right now. Try again in a moment.");
            default:
                return BillingResult.Failed("Google Play couldn't complete the purchase.");
        }
    }

    private sealed class StateListener(TaskCompletionSource<bool> connected) : Java.Lang.Object, IBillingClientStateListener
    {
        // Reconnecting is the client's own doing (EnableAutoServiceReconnection).
        public void OnBillingServiceDisconnected()
        {
        }

        public void OnBillingSetupFinished(PlayResult result) => connected.TrySetResult(result.ResponseCode == BillingResponseCode.Ok);
    }

    private sealed class ProductDetailsListener : Java.Lang.Object, IProductDetailsResponseListener
    {
        private readonly TaskCompletionSource<IList<ProductDetails>> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IList<ProductDetails>> Products => answer.Task;

        public void OnProductDetailsResponse(PlayResult result, QueryProductDetailsResult details)
        {
            if (result.ResponseCode == BillingResponseCode.Ok)
            {
                answer.TrySetResult(details.ProductDetailsList);
            }
            else
            {
                answer.TrySetException(new InvalidOperationException($"Google Play answered {result.ResponseCode}: {result.DebugMessage}"));
            }
        }
    }

    private sealed class PurchasesListener(BillingService service) : Java.Lang.Object, IPurchasesUpdatedListener
    {
        public void OnPurchasesUpdated(PlayResult result, IList<Purchase>? purchases) => service.OnPurchasesUpdated(result, purchases);
    }
}
