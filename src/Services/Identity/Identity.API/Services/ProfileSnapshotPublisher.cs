using Identity.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Identity.API.Services;

/// <summary>
/// Sends every user's display name and plan as a <see cref="UserProfileSnapshotIntegrationEvent"/> shortly after start
/// and then daily. Social, which started after most users registered, learns their names from it; Tracking their plans;
/// a lost profile or plan event heals.
/// </summary>
public sealed partial class ProfileSnapshotPublisher(IServiceScopeFactory scopes, TimeProvider time, ILogger<ProfileSnapshotPublisher> logger)
    : BackgroundService
{
    /// <summary>
    /// Lets consumers bind their queues after a joint start.
    /// </summary>
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private const int ProfilesPerBatch = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(FirstDelay, time, stoppingToken);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await PublishAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SnapshotsFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PublishAsync(CancellationToken ct)
    {
        var sent = 0;
        string? after = null;
        while (true)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityContext>();
            var outbox = scope.ServiceProvider.GetRequiredService<IIntegrationEventOutbox>();

            var batch = await db.Profiles.AsNoTracking()
                // Compared in the database, by its own collation; the overload with a StringComparison isn't translated.
#pragma warning disable CA1309
                .Where(p => after == null || string.Compare(p.UserId, after) > 0)
#pragma warning restore CA1309
                .OrderBy(p => p.UserId)
                .Take(ProfilesPerBatch)
                .Select(p => new { p.UserId, p.DisplayName, Plan = p.EffectivePlan, PlanChangedAtUtc = p.EffectivePlanChangedAtUtc, p.AvatarVersion, p.AvatarUrl })
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var profile in batch)
            {
                outbox.Add(new UserProfileSnapshotIntegrationEvent(profile.UserId, profile.DisplayName, profile.Plan,
                    profile.PlanChangedAtUtc is { } changed ? new DateTimeOffset(changed, TimeSpan.Zero) : null,
                    UserProfile.AvatarOf(profile.UserId, profile.AvatarVersion, profile.AvatarUrl)));
            }
            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
            sent += batch.Count;
            after = batch[^1].UserId;
        }

        SnapshotsSent(logger, sent);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't send profile snapshots; trying again in a day")]
    private static partial void SnapshotsFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent profile snapshots for {Profiles} users")]
    private static partial void SnapshotsSent(ILogger logger, int profiles);
}
