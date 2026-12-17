using Financials.API.Payments;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Financials.API.Services;

/// <summary>
/// Asks Google Play about each of its subscriptions whose paid period has ended here, so a renewal, a cancellation or an
/// end is recorded even where Play's notifications aren't set up or one was lost. It runs well inside the grace
/// <see cref="SubscriptionLapse"/> gives, so a subscription Play renewed isn't ended for want of word.
/// </summary>
public sealed partial class StoreSubscriptionRefresher(IServiceScopeFactory scopes, TimeProvider time, IOptions<PaymentOptions> options,
    ILogger<StoreSubscriptionRefresher> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private const int Batch = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!options.Value.GooglePlay.Configured)
            {
                continue;
            }
            try
            {
                await RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RunFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// The subscriptions due a look, longest overdue first; each in a scope of its own, so one that fails doesn't hold
    /// up the rest. Returns how many were asked about.
    /// </summary>
    internal async Task<int> RefreshAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        List<string> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            due = await scope.ServiceProvider.GetRequiredService<FinancialsContext>().Subscriptions.AsNoTracking()
                .Where(s => s.Provider == GooglePlayPaymentProvider.ProviderName && s.Status == SubscriptionStatus.Active && s.CurrentPeriodEndUtc <= now)
                .OrderBy(s => s.CurrentPeriodEndUtc).Take(Batch).Select(s => s.ProviderSubscriptionId).ToListAsync(ct);
        }
        foreach (var token in due)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<GooglePlayPurchases>().SyncAsync(token, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RunFailed(logger, ex);
            }
        }
        return due.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Asking Google Play about a subscription whose period ended failed; trying again in half an hour")]
    private static partial void RunFailed(ILogger logger, Exception exception);
}
