using Social.API.Apis;
using Social.Data;

namespace Social.API.Predictions;

/// <summary>
/// Makes Plot twist answers final once they have waited their day (<see cref="PredictionRules.SettleWait"/>) with
/// nobody looking. An answer enough players agree on is final at once, when the last of them says so
/// (<see cref="PredictionsApi"/>); this is for the rest. Several instances can run at once: each league is settled
/// under its lock, and the second finds nothing left.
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
                await SettleDueAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SettlingFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// One look: every answer that has waited its day is made final.
    /// </summary>
    public static Task SettleDueAsync(IServiceProvider services, CancellationToken ct) =>
        PredictionsApi.SettleDueAsync(services.GetRequiredService<SocialContext>(), services.GetRequiredService<TimeProvider>(), ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settling due Plot twist answers failed")]
    private static partial void SettlingFailed(ILogger logger, Exception exception);
}
