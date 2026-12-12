using Social.API.Apis;
using Social.Data;
using TvTracker.Persistence;

namespace Social.API.Picks;

/// <summary>
/// Closes the rounds whose time has come while nobody was looking. A round is also closed when someone reads it or
/// its group (<see cref="GroupsApi"/>), which is what makes its closing time exact for whoever is there; this is for
/// the rest, so the members hear of the pick, and get it on their lists, within a minute of the time they were given.
/// Several instances can run at once: of two closing the same round, one does and the other finds it done.
/// </summary>
public sealed partial class DueRoundCloser(IServiceScopeFactory scopes, TimeProvider time, ILogger<DueRoundCloser> logger) : BackgroundService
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
                await CloseDueAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ClosingFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// One look: every open round whose time has come is closed, and its news sent.
    /// </summary>
    public static Task CloseDueAsync(IServiceProvider services, CancellationToken ct) =>
        GroupsApi.CloseDueAsync(services.GetRequiredService<SocialContext>(), _ => true, services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<IIntegrationEventOutbox>(), ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Closing due pick rounds failed")]
    private static partial void ClosingFailed(ILogger logger, Exception exception);
}
