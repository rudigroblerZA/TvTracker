using Social.API.Apis;
using Social.Data;
using TvTracker.Persistence;

namespace Social.API.Predictions;

/// <summary>
/// Plot twist's look at the clock, once a minute, for what nobody's request does:
/// <list type="bullet">
/// <item><b>Settling:</b> answers that have waited their day (<see cref="PredictionRules.SettleWait"/>) become final.
/// An answer enough players agree on is final at once, when the last of them says so (<see cref="PredictionsApi"/>);
/// this is for the rest.</item>
/// <item><b>Reminding:</b> the members of a league that locks within a day are told, once.</item>
/// </list>
/// Several instances can run at once: each league is settled under its lock and marked as it is told, so the second
/// finds nothing left.
/// </summary>
public sealed partial class LeagueSettler(IServiceScopeFactory scopes, TimeProvider time, ILogger<LeagueSettler> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await LookAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SettlingFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// One look: every answer that has waited its day is made final, and every league about to lock reminds its
    /// members.
    /// </summary>
    public static async Task LookAsync(IServiceProvider services, CancellationToken ct)
    {
        var (db, time, outbox) = (services.GetRequiredService<SocialContext>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<IIntegrationEventOutbox>());
        await PredictionsApi.SettleDueAsync(db, time, outbox, ct);
        await PredictionsApi.RemindDueAsync(db, time, outbox, ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Plot twist's look at due answers and reminders failed")]
    private static partial void SettlingFailed(ILogger logger, Exception exception);
}
