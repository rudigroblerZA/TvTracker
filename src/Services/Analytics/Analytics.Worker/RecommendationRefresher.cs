using Analytics.Data;
using Microsoft.EntityFrameworkCore;

namespace Analytics.Worker;

/// <summary>
/// Works out again the "for you" lists that are due (<see cref="RecommendationsDue"/>), so that a request only reads
/// stored rows. A member's row is taken away only once their list is stored, and only if nothing marked them again
/// meanwhile: a change that came while it was worked out, a list that failed and a worker stopped halfway all leave
/// the row for the next round.
/// </summary>
public sealed partial class RecommendationRefresher(IServiceScopeFactory scopeFactory, ILogger<RecommendationRefresher> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);
    private const int MembersPerRound = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var rebuilt = await RefreshAsync(stoppingToken);
                if (rebuilt > 0)
                {
                    RecommendationsRebuilt(logger, rebuilt);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RefreshFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// One round: the longest-waiting members' lists. Returns how many were worked out.
    /// </summary>
    internal async Task<int> RefreshAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AnalyticsContext>();
        var store = scope.ServiceProvider.GetRequiredService<RecommendationStore>();

        var due = await db.RecommendationsDue.AsNoTracking().OrderBy(d => d.MarkedAtUtc).Take(MembersPerRound).ToListAsync(ct);
        var rebuilt = 0;
        foreach (var member in due)
        {
            try
            {
                await store.RebuildAsync(member.UserId, ct);

                // Waits for a handler that marked the member again and hasn't finished, then finds its version.
                await db.RecommendationsDue.Where(d => d.UserId == member.UserId && d.Version == member.Version).ExecuteDeleteAsync(ct);
                rebuilt++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RebuildFailed(logger, ex);
            }
            db.ChangeTracker.Clear();
        }
        return rebuilt;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Rebuilt recommendations for {Count} members")]
    private static partial void RecommendationsRebuilt(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't rebuild a member's recommendations; they are due again")]
    private static partial void RebuildFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recommendation refresh failed")]
    private static partial void RefreshFailed(ILogger logger, Exception exception);
}
