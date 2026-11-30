using Financials.API.Payments;
using Financials.Data;
using Microsoft.EntityFrameworkCore;

namespace Financials.API.Services;

/// <summary>
/// Stops, at their providers, the subscriptions the app has ended (<see cref="ProviderStop"/>): one whose payment was
/// refunded in full, or whose account was deleted while the provider wasn't answering. Without it the provider renews
/// the subscription and charges someone who has no plan here.
/// <list type="bullet">
/// <item><b>Every minute,</b> the ones that are due, oldest first.</item>
/// <item><b>Done</b> when the provider says so, or says it has no such subscription (it ended it itself, as it may after
/// a refund). The row then goes.</item>
/// <item><b>After a failure</b> it is tried again later, a little longer each time (<see cref="RetryIn"/>), and for as
/// long as it takes; from the fifth failure it is logged as an error, for someone to stop by hand.</item>
/// <item><b>One copy of the service runs,</b> so rows aren't claimed.</item>
/// </list>
/// </summary>
public sealed class ProviderStopper(IServiceScopeFactory scopes, TimeProvider time, ILogger<ProviderStopper> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private const int Batch = 20;

    /// <summary>
    /// Failures after which a stop that still fails is an error for someone to act on, not a warning.
    /// </summary>
    internal const int AttemptsBeforeAlarm = 5;

    /// <summary>
    /// A stop to work through: now, the first time.
    /// </summary>
    public static ProviderStop For(Subscription subscription, string reason, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        Provider = subscription.Provider,
        ProviderSubscriptionId = subscription.ProviderSubscriptionId,
        Reason = reason,
        CreatedAtUtc = nowUtc,
        NextAttemptAtUtc = nowUtc
    };

    /// <summary>
    /// How long after its nth failure a stop is tried again: 2 minutes, then 4, 8 and so on, 6 hours at most.
    /// </summary>
    internal static TimeSpan RetryIn(int failures) =>
        TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Clamp(failures, 1, 16)), 6 * 60));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await StopDueAsync(scope.ServiceProvider.GetRequiredService<FinancialsContext>(),
                    scope.ServiceProvider.GetRequiredService<PaymentProviders>(), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Stopping ended subscriptions at their providers failed; trying again in a minute");
            }
        }
    }

    /// <summary>
    /// Tries each stop that is due once; returns how many were stopped.
    /// </summary>
    internal async Task<int> StopDueAsync(FinancialsContext db, PaymentProviders providers, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var due = await db.ProviderStops.Where(s => s.NextAttemptAtUtc <= now).OrderBy(s => s.NextAttemptAtUtc).Take(Batch).ToListAsync(ct);
        var stopped = 0;
        foreach (var stop in due)
        {
            if (await TryStopAsync(providers, stop, ct) is { } error)
            {
                stop.Attempts++;
                stop.LastError = error.Length > 512 ? error[..512] : error;
                stop.NextAttemptAtUtc = now + RetryIn(stop.Attempts);
                logger.Log(stop.Attempts >= AttemptsBeforeAlarm ? LogLevel.Error : LogLevel.Warning,
                    "Subscription {Subscription} ({Reason}) couldn't be stopped at {Provider} after {Attempts} tries: {Error}. Next try at {Next:u}; stop it there by hand if this goes on",
                    stop.ProviderSubscriptionId, stop.Reason, stop.Provider, stop.Attempts, error, stop.NextAttemptAtUtc);
            }
            else
            {
                db.ProviderStops.Remove(stop);
                stopped++;
                logger.LogInformation("Subscription {Subscription} ({Reason}) stopped at {Provider}", stop.ProviderSubscriptionId, stop.Reason, stop.Provider);
            }
            // One at a time: a later one's failure to save mustn't undo what is known about an earlier one.
            await db.SaveChangesAsync(ct);
        }
        return stopped;
    }

    /// <summary>
    /// Null when the subscription is stopped (or the provider has none by that id any more), else what went wrong.
    /// </summary>
    private static async Task<string?> TryStopAsync(PaymentProviders providers, ProviderStop stop, CancellationToken ct)
    {
        if (providers.Named(stop.Provider) is not { } provider)
        {
            return $"No provider named '{stop.Provider}' is set up here.";
        }
        try
        {
            // The provider's call takes a subscription and reads only its id at the provider.
            await provider.CancelAsync(new Subscription
            {
                UserId = "", Provider = stop.Provider, ProviderSubscriptionId = stop.ProviderSubscriptionId, Plan = "", Interval = ""
            }, now: true, ct);
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ex.Message;
        }
    }
}
