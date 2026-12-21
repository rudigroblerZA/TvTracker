using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// Financials.API: buying and keeping a plan, and for admins the payment settings, revenue, affiliate programs and
/// report, and the books.
/// </summary>
public sealed class FinancialsClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    /// <summary>
    /// How payments are set up; null for anyone but an admin.
    /// </summary>
    public Task<PaymentSettings?> GetPaymentSettingsAsync(CancellationToken ct = default) =>
        GetAsync<PaymentSettings>(ApiClients.Financials, "api/v1/admin/payments/settings", ct);

    public Task<PaymentSettings?> SavePaymentSettingsAsync(SavePaymentSettings settings, CancellationToken ct = default) =>
        SendAsync<PaymentSettings>(ApiClients.Financials, HttpMethod.Put, "api/v1/admin/payments/settings", settings, ct);

    /// <summary>
    /// Deletes what was set here, keys included: configuration alone is in force again.
    /// </summary>
    public Task<PaymentSettings?> ClearPaymentSettingsAsync(CancellationToken ct = default) =>
        SendAsync<PaymentSettings>(ApiClients.Financials, HttpMethod.Delete, "api/v1/admin/payments/settings", null, ct);

    /// <summary>
    /// Asks Google Play whether the app's subscriptions are there and can be bought; null for anyone but an admin.
    /// </summary>
    public Task<StoreCheck?> CheckGooglePlayAsync(CancellationToken ct = default) =>
        GetAsync<StoreCheck>(ApiClients.Financials, "api/v1/admin/payments/stores/googleplay/check", ct);

    public Task<PlanPrices?> GetPlanPricesAsync(CancellationToken ct = default) =>
        GetAsync<PlanPrices>(ApiClients.Financials, "api/v1/plans/prices", ct);

    /// <summary>
    /// The caller's subscription (active, else the latest); null when they've never had one.
    /// </summary>
    public Task<PlanSubscription?> GetSubscriptionAsync(CancellationToken ct = default) =>
        GetAsync<PlanSubscription>(ApiClients.Financials, "api/v1/me/subscription", ct);

    /// <summary>
    /// Starts a checkout for <paramref name="plan"/> by the month or year; the page sends the browser to its address.
    /// </summary>
    public Task<CheckoutLink?> StartCheckoutAsync(string plan, string interval, CancellationToken ct = default) =>
        SendAsync<CheckoutLink>(ApiClients.Financials, HttpMethod.Post, "api/v1/me/checkout", new { plan, interval }, ct);

    /// <summary>
    /// Presents a purchase made in the app's store, for Financials to check with the store and record. The member's
    /// subscription once it has; null while the store hasn't been paid yet, or has no such purchase.
    /// </summary>
    public Task<PlanSubscription?> ClaimStorePurchaseAsync(string store, string token, CancellationToken ct = default) =>
        SendAsync<PlanSubscription>(ApiClients.Financials, HttpMethod.Post, "api/v1/me/store-purchases", new { store, token }, ct);

    public Task<PlanSubscription?> CancelSubscriptionAsync(CancellationToken ct = default) =>
        SendAsync<PlanSubscription>(ApiClients.Financials, HttpMethod.Post, "api/v1/me/subscription/cancel", null, ct);

    public Task<PlanSubscription?> ResumeSubscriptionAsync(CancellationToken ct = default) =>
        SendAsync<PlanSubscription>(ApiClients.Financials, HttpMethod.Post, "api/v1/me/subscription/resume", null, ct);

    /// <summary>
    /// What subscriptions bring in over the last <paramref name="days"/> days; null for anyone but an admin.
    /// </summary>
    public Task<RevenueReport?> GetRevenueReportAsync(int days, CancellationToken ct = default) =>
        GetAsync<RevenueReport>(ApiClients.Financials, $"api/v1/admin/revenue?days={days}", ct);

    /// <summary>
    /// Affiliate links' report for the last <paramref name="days"/> days; null for anyone but an admin, or with the flag off.
    /// </summary>
    public Task<AffiliateReport?> GetAffiliateReportAsync(int days, CancellationToken ct = default) =>
        GetAsync<AffiliateReport>(ApiClients.Financials, $"api/v1/affiliates/report?days={days}", ct);

    /// <summary>
    /// The affiliate programs admins set up in Settings, and the others in force; null for anyone but an admin.
    /// </summary>
    public Task<AffiliatePrograms?> GetAffiliateProgramsAsync(CancellationToken ct = default) =>
        GetAsync<AffiliatePrograms>(ApiClients.Financials, "api/v1/affiliates/programs", ct);

    /// <summary>
    /// False when it didn't happen: affiliate links are switched off, or the viewer isn't an admin.
    /// </summary>
    public async Task<bool> SaveAffiliateProgramAsync(string name, SaveAffiliateProgram program, CancellationToken ct = default) =>
        await SendAsync<string>(ApiClients.Financials, HttpMethod.Put, $"api/v1/affiliates/programs/{Uri.EscapeDataString(name)}", program, ct) is not null;

    /// <summary>
    /// False when there was nothing to remove, or the viewer may not.
    /// </summary>
    public async Task<bool> DeleteAffiliateProgramAsync(string name, CancellationToken ct = default) =>
        await SendAsync<string>(ApiClients.Financials, HttpMethod.Delete, $"api/v1/affiliates/programs/{Uri.EscapeDataString(name)}", null, ct) is not null;

    /// <summary>
    /// Adds a test program for each main streaming service that has none; how many were added, or null when it
    /// didn't happen (switched off, or not an admin).
    /// </summary>
    public Task<int?> AddStarterAffiliateProgramsAsync(CancellationToken ct = default) =>
        SendAsync<int?>(ApiClients.Financials, HttpMethod.Post, "api/v1/affiliates/programs/starters", null, ct);

    /// <summary>
    /// Income, the estimated payment fees, costs and what's left for the last <paramref name="months"/> months, by
    /// currency; null for anyone but an admin.
    /// </summary>
    public Task<FinancialStatement?> GetStatementAsync(int months, CancellationToken ct = default) =>
        GetAsync<FinancialStatement>(ApiClients.Financials, $"api/v1/financials?months={months}", ct);

    public async Task<IReadOnlyList<CostItem>> GetCostsAsync(CancellationToken ct = default) =>
        await GetAsync<List<CostItem>>(ApiClients.Financials, "api/v1/financials/costs", ct) ?? [];

    /// <summary>
    /// Adds a cost, or changes the one with <paramref name="id"/>; null when it didn't happen (not an admin, or the
    /// cost is gone).
    /// </summary>
    public Task<CostItem?> SaveCostAsync(Guid? id, SaveCostItem cost, CancellationToken ct = default) =>
        id is { } existing
            ? SendAsync<CostItem>(ApiClients.Financials, HttpMethod.Put, $"api/v1/financials/costs/{existing}", cost, ct)
            : SendAsync<CostItem>(ApiClients.Financials, HttpMethod.Post, "api/v1/financials/costs", cost, ct);

    public Task DeleteCostAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Financials, HttpMethod.Delete, $"api/v1/financials/costs/{id}", null, ct);

    /// <summary>
    /// The payment provider's rate behind the fee estimate; null for anyone but an admin.
    /// </summary>
    public Task<FeeSettings?> GetFeesAsync(CancellationToken ct = default) =>
        GetAsync<FeeSettings>(ApiClients.Financials, "api/v1/financials/fees", ct);

    public Task<FeeSettings?> SaveFeesAsync(decimal percent, decimal @fixed, CancellationToken ct = default) =>
        SendAsync<FeeSettings>(ApiClients.Financials, HttpMethod.Put, "api/v1/financials/fees", new { percent, @fixed }, ct);

    public Task<FeeSettings?> ClearFeesAsync(CancellationToken ct = default) =>
        SendAsync<FeeSettings>(ApiClients.Financials, HttpMethod.Delete, "api/v1/financials/fees", null, ct);
}
