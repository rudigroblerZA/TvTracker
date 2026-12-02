using System.Net;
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
/// <item><b>Renewed meanwhile:</b> a stop that didn't get through before the period ended lets the provider renew the
/// subscription and charge for it, which shows here as the subscription running again. Nobody chose that (a member
/// who buys again gets a new subscription at the provider, under a new id), so it is still stopped, and an error is
/// logged for someone to refund the renewal by hand.</item>
/// <item><b>After a failure</b> it is tried again later, a little longer each time (<see cref="RetryIn"/>); from the
/// fifth failure it is logged as an error, for someone to stop by hand.</item>
/// <item><b>Given up</b>, with an error in the log, when the provider refuses the request outright (an answer that
/// asking again won't change), or after <see cref="GiveUpAfter"/> of failures.</item>
/// <item><b>More than one copy of the service:</b> rows aren't claimed, so two may ask the provider about the same
/// stop; the one that finds the row already gone carries on with the next.</item>
/// </list>
/// </summary>
public sealed partial class ProviderStopper(IServiceScopeFactory scopes, TimeProvider time, ILogger<ProviderStopper> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private const int Batch = 20;

    /// <summary>
    /// Failures after which a stop that still fails is an error for someone to act on, not a warning.
    /// </summary>
    internal const int AttemptsBeforeAlarm = 5;

    /// <summary>
    /// How long a stop that keeps failing is tried for before it is dropped.
    /// </summary>
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(30);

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
                RunFailed(logger, ex);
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
            if (await db.Subscriptions.AnyAsync(x => x.Provider == stop.Provider && x.ProviderSubscriptionId == stop.ProviderSubscriptionId
                && x.Status == SubscriptionStatus.Active, ct))
            {
                RenewedBeforeStopped(logger,
                    stop.ProviderSubscriptionId, stop.Reason, stop.Provider);
            }
            var (outcome, error) = await TryStopAsync(providers, stop, ct);
            if (outcome == Outcome.Stopped)
            {
                db.ProviderStops.Remove(stop);
                stopped++;
                Stopped(logger, stop.ProviderSubscriptionId, stop.Reason, stop.Provider);
            }
            else if (outcome == Outcome.Refused || now - stop.CreatedAtUtc >= GiveUpAfter)
            {
                db.ProviderStops.Remove(stop);
                GaveUp(logger,
                    stop.ProviderSubscriptionId, stop.Reason, stop.Provider, stop.Attempts + 1, error);
            }
            else
            {
                stop.Attempts++;
                stop.LastError = error!.Length > 512 ? error[..512] : error;
                stop.NextAttemptAtUtc = now + RetryIn(stop.Attempts);
                StopFailed(logger, stop.Attempts >= AttemptsBeforeAlarm ? LogLevel.Error : LogLevel.Warning,
                    stop.ProviderSubscriptionId, stop.Reason, stop.Provider, stop.Attempts, error, stop.NextAttemptAtUtc);
            }
            try
            {
                // One at a time: a later one's failure to save mustn't undo what is known about an earlier one.
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another copy of the service dealt with this one first.
                db.Entry(stop).State = EntityState.Detached;
            }
        }
        return stopped;
    }

    private enum Outcome { Stopped, Failed, Refused }

    /// <summary>
    /// Stopped when the provider says so or has no subscription by that id any more; refused when its answer is one
    /// that asking again won't change (the request itself is turned down: 400, 409, 422); failed otherwise (down,
    /// timing out, a key that is wrong for now), with what went wrong. A provider whose own answers mean something
    /// else settles them before they get here (Polar's 403 for one already revoked, its 409 for one being updated).
    /// </summary>
    private static async Task<(Outcome, string? Error)> TryStopAsync(PaymentProviders providers, ProviderStop stop, CancellationToken ct)
    {
        if (providers.Named(stop.Provider) is not { } provider)
        {
            return (Outcome.Failed, $"No provider named '{stop.Provider}' is set up here.");
        }
        try
        {
            // The provider's call takes a subscription and reads only its id at the provider.
            await provider.CancelAsync(new Subscription
            {
                UserId = "",
                Provider = stop.Provider,
                ProviderSubscriptionId = stop.ProviderSubscriptionId,
                Plan = "",
                Interval = ""
            }, now: true, ct);
            return (Outcome.Stopped, null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return (Outcome.Stopped, null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            return (Outcome.Refused, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (Outcome.Failed, ex.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stopping ended subscriptions at their providers failed; trying again in a minute")]
    private static partial void RunFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Subscription {Subscription} ({Reason}) was renewed at {Provider} before it could be stopped: it is being stopped now, and the renewal's payment needs refunding there by hand")]
    private static partial void RenewedBeforeStopped(ILogger logger, string subscription, string reason, string provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription {Subscription} ({Reason}) stopped at {Provider}")]
    private static partial void Stopped(ILogger logger, string subscription, string reason, string provider);

    [LoggerMessage(Level = LogLevel.Error, Message = "Giving up on stopping subscription {Subscription} ({Reason}) at {Provider} after {Attempts} tries: {Error}. Check it there by hand")]
    private static partial void GaveUp(ILogger logger, string subscription, string reason, string provider, int attempts, string? error);

    [LoggerMessage(Message = "Subscription {Subscription} ({Reason}) couldn't be stopped at {Provider} after {Attempts} tries: {Error}. Next try at {Next:u}; stop it there by hand if this goes on")]
    private static partial void StopFailed(ILogger logger, LogLevel level, string subscription, string reason, string provider, int attempts, string? error, DateTime next);
}
