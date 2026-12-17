using Foundation;
using Microsoft.Extensions.Logging;
using StoreKit;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Services;

namespace TvTracker.Mobile.Services.Billing;

// StoreKit 1, as the .NET MAUI billing sample uses it: deprecated from iOS 18 but working, and StoreKit 2 has no C#
// bindings to speak of.
#pragma warning disable CA1422 // Validate platform compatibility

/// <summary>
/// The App Store, for iOS and Mac Catalyst both. The plans are auto-renewing subscriptions in App Store Connect under
/// the ids of <see cref="StoreProducts.All"/>, in one subscription group.
/// <list type="bullet">
/// <item><b>A purchase carries the member's tag</b> (<c>applicationUsername</c>).</item>
/// <item><b>What Financials would check is the original transaction's id,</b> which the App Store Server API looks a
/// subscription up by. Financials has no App Store check yet, so the plan page doesn't sell here until it has
/// (<c>PlanPrices.Stores</c>); this is the app's half, ready for it.</item>
/// </list>
/// </summary>
public sealed class BillingService(ILogger<BillingService> logger) : BaseBillingService(logger)
{
    private readonly Dictionary<string, SKProduct> products = [];
    private TransactionObserver? observer;

    /// <summary>
    /// The purchase the sheet is open for; the App Store answers through the payment queue's observer.
    /// </summary>
    private (string ProductId, TaskCompletionSource<BillingResult> Done)? buying;

    /// <summary>
    /// A restore in progress, with what it has brought back so far.
    /// </summary>
    private (List<BillingPurchase> Found, TaskCompletionSource<IReadOnlyList<BillingPurchase>> Done)? restoring;

    public override string Store => StoreProducts.AppStore;

    protected override Task<bool> InitializePlatformAsync()
    {
        if (!SKPaymentQueue.CanMakePayments)
        {
            return Task.FromResult(false);
        }
        if (observer is null)
        {
            observer = new TransactionObserver(this);
            SKPaymentQueue.DefaultQueue.AddTransactionObserver(observer);
        }
        return Task.FromResult(true);
    }

    protected override async Task<IReadOnlyList<BillingProduct>> GetPlatformProductsAsync(IReadOnlyList<string> productIds)
    {
        var answered = new ProductsRequestDelegate();
        using var request = new SKProductsRequest(NSSet.MakeNSObjectSet([.. productIds.Select(id => new NSString(id))])) { Delegate = answered };
        request.Start();
        var found = new List<BillingProduct>();
        foreach (var product in await answered.Products)
        {
            products[product.ProductIdentifier] = product;
            using var money = new NSNumberFormatter { NumberStyle = NSNumberFormatterStyle.Currency, Locale = product.PriceLocale };
            found.Add(new BillingProduct(product.ProductIdentifier, money.StringFromNumber(product.Price)));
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
            return BillingResult.Failed("The App Store doesn't have that plan for sale.");
        }
        var payment = SKMutablePayment.PaymentWithProduct(product);
        if (accountTag is { Length: > 0 })
        {
            payment.ApplicationUsername = accountTag;
        }
        var done = new TaskCompletionSource<BillingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        buying = (productId, done);
        SKPaymentQueue.DefaultQueue.AddPayment(payment);
        return await done.Task;
    }

    protected override async Task<IReadOnlyList<BillingPurchase>> RestorePlatformPurchasesAsync()
    {
        var done = new TaskCompletionSource<IReadOnlyList<BillingPurchase>>(TaskCreationOptions.RunContinuationsAsynchronously);
        restoring = ([], done);
        SKPaymentQueue.DefaultQueue.RestoreCompletedTransactions();
        return await done.Task;
    }

    private static BillingPurchase? Purchase(SKPaymentTransaction transaction) =>
        transaction.Payment?.ProductIdentifier is { } product
        && (transaction.OriginalTransaction?.TransactionIdentifier ?? transaction.TransactionIdentifier) is { Length: > 0 } id
            ? new BillingPurchase(product, id)
            : null;

    private void OnTransaction(SKPaymentTransaction transaction)
    {
        var product = transaction.Payment?.ProductIdentifier;
        var sheet = buying is var (productId, done) && productId == product ? done : null;
        switch (transaction.TransactionState)
        {
            case SKPaymentTransactionState.Purchased:
                SKPaymentQueue.DefaultQueue.FinishTransaction(transaction);
                Finish(sheet, Purchase(transaction) is { } bought ? new BillingResult(bought) : BillingResult.Failed("The App Store didn't complete the purchase."));
                break;
            case SKPaymentTransactionState.Restored:
                SKPaymentQueue.DefaultQueue.FinishTransaction(transaction);
                if (Purchase(transaction) is { } restored && restoring is var (found, _) && found.TrueForAll(p => p.Token != restored.Token))
                {
                    found.Add(restored);
                }
                break;
            case SKPaymentTransactionState.Deferred:
                // Waiting on someone else's say (Ask to Buy): it arrives as a purchase later, with no sheet open.
                Finish(sheet, new BillingResult(Pending: true));
                break;
            case SKPaymentTransactionState.Failed:
                SKPaymentQueue.DefaultQueue.FinishTransaction(transaction);
                Finish(sheet, transaction.Error?.Code == (long)SKError.PaymentCancelled
                    ? new BillingResult(Cancelled: true)
                    : BillingResult.Failed(transaction.Error?.LocalizedDescription ?? "The App Store couldn't complete the purchase."));
                break;
        }
    }

    private void Finish(TaskCompletionSource<BillingResult>? sheet, BillingResult result)
    {
        if (sheet is not null)
        {
            buying = null;
            sheet.TrySetResult(result);
        }
    }

    private void OnRestoreFinished(NSError? error)
    {
        if (restoring is not var (found, done))
        {
            return;
        }
        restoring = null;
        if (error is null || found.Count > 0)
        {
            done.TrySetResult(found);
        }
        else
        {
            done.TrySetException(new InvalidOperationException(error.LocalizedDescription));
        }
    }

    private sealed class ProductsRequestDelegate : NSObject, ISKProductsRequestDelegate
    {
        private readonly TaskCompletionSource<SKProduct[]> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SKProduct[]> Products => answer.Task;

        [Export("productsRequest:didReceiveResponse:")]
        public void ReceivedResponse(SKProductsRequest request, SKProductsResponse response) => answer.TrySetResult(response.Products ?? []);

        [Export("request:didFailWithError:")]
        public void RequestFailed(SKRequest request, NSError error) => answer.TrySetException(new InvalidOperationException(error.LocalizedDescription));
    }

    private sealed class TransactionObserver(BillingService service) : SKPaymentTransactionObserver
    {
        public override void UpdatedTransactions(SKPaymentQueue queue, SKPaymentTransaction[] transactions)
        {
            foreach (var transaction in transactions)
            {
                service.OnTransaction(transaction);
            }
        }

        public override void RestoreCompletedTransactionsFinished(SKPaymentQueue queue) => service.OnRestoreFinished(null);

        public override void RestoreCompletedTransactionsFailedWithError(SKPaymentQueue queue, NSError error) => service.OnRestoreFinished(error);
    }
}
#pragma warning restore CA1422
