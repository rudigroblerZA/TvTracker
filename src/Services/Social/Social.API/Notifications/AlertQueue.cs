using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;

namespace Social.API.Notifications;

/// <summary>
/// The alerts that go to a show's every follower, set down to be made later (<see cref="PendingAlert"/>).
/// <list type="bullet">
/// <item><b>Why not as the event is heard:</b> Social hears its events one at a time. A well-followed show's alert is
/// thousands of rows and a flag check per follower, and while that ran, follows, watches and a group's news waited
/// behind it, the feed with them. Hearing one now writes a row, and <see cref="AlertFanOutWorker"/> does the rest.</item>
/// <item><b>Which:</b> a new episode, a season announced, a show's status, a season's verdict and a crossover. An
/// alert for one member (a group's pick, a billing notice) is a row or two and is still made as it is heard.</item>
/// <item><b>Heard twice:</b> the row is keyed by the event, so it is there once. Should the event arrive again after
/// its alert was made, the makers leave out whoever was already told.</item>
/// </list>
/// </summary>
public sealed class AlertQueueHandler(SocialContext db, TimeProvider time, AlertSignal signal) :
    IIntegrationEventHandler<EpisodeAiredIntegrationEvent>,
    IIntegrationEventHandler<SeasonAnnouncedIntegrationEvent>,
    IIntegrationEventHandler<ShowStatusChangedIntegrationEvent>,
    IIntegrationEventHandler<SeasonVerdictIntegrationEvent>,
    IIntegrationEventHandler<CrossoverScheduledIntegrationEvent>
{
    public Task HandleAsync(EpisodeAiredIntegrationEvent e, CancellationToken ct) => QueueAsync(e, ct);

    public Task HandleAsync(SeasonAnnouncedIntegrationEvent e, CancellationToken ct) => QueueAsync(e, ct);

    public Task HandleAsync(ShowStatusChangedIntegrationEvent e, CancellationToken ct) => QueueAsync(e, ct);

    public Task HandleAsync(SeasonVerdictIntegrationEvent e, CancellationToken ct) => QueueAsync(e, ct);

    public Task HandleAsync(CrossoverScheduledIntegrationEvent e, CancellationToken ct) => QueueAsync(e, ct);

    private async Task QueueAsync(IntegrationEvent e, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var content = JsonSerializer.Serialize(e, e.GetType(), AlertMakers.Json);
        // One statement, the same done twice: an event heard again finds its row and adds nothing.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO notification_pending_alerts ("EventId", "EventType", "Content", "ReceivedAtUtc", "DueAtUtc", "Attempts")
            VALUES ({e.Id}, {EventName.For(e.GetType())}, {content}, {now}, {now}, 0)
            ON CONFLICT DO NOTHING
            """, ct);
        signal.Raise();
    }
}

/// <summary>
/// Wakes <see cref="AlertFanOutWorker"/> when an alert is set down, so it needn't wait for its next look.
/// </summary>
public sealed class AlertSignal
{
    // Room for one: raised twice before the worker looks is raised once.
    private readonly Channel<bool> raised = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Raise() => raised.Writer.TryWrite(true);

    /// <summary>
    /// Returns when raised, or after <paramref name="atMost"/>.
    /// </summary>
    public async Task WaitAsync(TimeSpan atMost, CancellationToken ct)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        waiting.CancelAfter(atMost);
        try
        {
            await raised.Reader.ReadAsync(waiting.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Time's up: look anyway.
        }
    }
}

/// <summary>
/// Which handler makes the alert for each kind of event set down, and how the event is kept.
/// </summary>
public static class AlertMakers
{
    // As the event bus writes its events.
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, (Type Event, Func<IServiceProvider, IntegrationEvent, CancellationToken, Task> Make)> Makers = new[]
    {
        Maker<EpisodeAiredIntegrationEvent, CatalogNotificationHandlers>(),
        Maker<SeasonAnnouncedIntegrationEvent, CatalogNotificationHandlers>(),
        Maker<ShowStatusChangedIntegrationEvent, CatalogNotificationHandlers>(),
        Maker<SeasonVerdictIntegrationEvent, AnalyticsNotificationHandlers>(),
        Maker<CrossoverScheduledIntegrationEvent, CrossoverNotificationHandler>()
    }.ToDictionary(m => m.Name, m => (m.Event, m.Make));

    private static (string Name, Type Event, Func<IServiceProvider, IntegrationEvent, CancellationToken, Task> Make) Maker<TEvent, THandler>()
        where TEvent : IntegrationEvent
        where THandler : IIntegrationEventHandler<TEvent> =>
        (EventName.For(typeof(TEvent)), typeof(TEvent), (services, e, ct) => services.GetRequiredService<THandler>().HandleAsync((TEvent)e, ct));

    public static IServiceCollection AddAlertMakers(this IServiceCollection services) => services
        .AddSingleton<AlertSignal>()
        .AddScoped<CatalogNotificationHandlers>()
        .AddScoped<AnalyticsNotificationHandlers>()
        .AddScoped<CrossoverNotificationHandler>()
        .AddHostedService<AlertFanOutWorker>();

    /// <summary>
    /// Makes the alert a row stands for. Throws when the row is of a kind unknown here or can't be read: it is tried
    /// again, and given up on, as any failure is.
    /// </summary>
    public static Task MakeAsync(IServiceProvider services, PendingAlert alert, CancellationToken ct)
    {
        if (!Makers.TryGetValue(alert.EventType, out var maker))
        {
            throw new InvalidOperationException($"No alert is made from {alert.EventType}.");
        }
        var e = (IntegrationEvent?)JsonSerializer.Deserialize(alert.Content, maker.Event, Json)
            ?? throw new InvalidOperationException($"The {alert.EventType} set down as {alert.EventId} is empty.");
        return maker.Make(services, e, ct);
    }
}

/// <summary>
/// Makes the alerts set down by <see cref="AlertQueueHandler"/>, oldest first, one at a time.
/// <list type="bullet">
/// <item><b>One at a time, even with several of this service running:</b> a row is claimed before its alert is made
/// (its due time moved on in one statement, which only one can win), and deleted when it is done.</item>
/// <item><b>A failure:</b> the row stays and comes due again after a wait that grows with each attempt. Followers told
/// before the failure aren't told again. After <see cref="MaxAttempts"/> the row is given up on, and the log says so.</item>
/// <item><b>Stopped half way:</b> the claim runs out after <see cref="ClaimedFor"/> and the row is taken up again.</item>
/// </list>
/// </summary>
public sealed partial class AlertFanOutWorker(IServiceScopeFactory scopes, AlertSignal signal, TimeProvider time, ILogger<AlertFanOutWorker> logger) : BackgroundService
{
    internal const int MaxAttempts = 8;
    internal static readonly TimeSpan ClaimedFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await MakeNextAsync(stoppingToken))
                {
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LookFailed(logger, ex);
            }
            try
            {
                await signal.WaitAsync(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Makes the oldest alert that is due. False when there was none to make.
    /// </summary>
    internal async Task<bool> MakeNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SocialContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var alert = await db.PendingAlerts.AsNoTracking().Where(a => a.DueAtUtc <= now).OrderBy(a => a.ReceivedAtUtc).FirstOrDefaultAsync(ct);
        if (alert is null)
        {
            return false;
        }
        // The claim: whoever moves the due time on has it. Lost to another, there may still be more to do.
        if (await db.PendingAlerts.Where(a => a.EventId == alert.EventId && a.DueAtUtc == alert.DueAtUtc)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.DueAtUtc, now + ClaimedFor).SetProperty(x => x.Attempts, x => x.Attempts + 1), ct) == 0)
        {
            return true;
        }

        try
        {
            await AlertMakers.MakeAsync(scope.ServiceProvider, alert, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            var attempts = alert.Attempts + 1;
            if (attempts >= MaxAttempts)
            {
                GivenUp(logger, ex, alert.EventType, alert.EventId, attempts);
                await db.PendingAlerts.Where(a => a.EventId == alert.EventId).ExecuteDeleteAsync(ct);
            }
            else
            {
                var wait = RetryAfter(attempts);
                MakingFailed(logger, ex, alert.EventType, alert.EventId, attempts, wait);
                await db.PendingAlerts.Where(a => a.EventId == alert.EventId)
                    .ExecuteUpdateAsync(a => a.SetProperty(x => x.DueAtUtc, time.GetUtcNow().UtcDateTime + wait), ct);
            }
            return true;
        }
        await db.PendingAlerts.Where(a => a.EventId == alert.EventId).ExecuteDeleteAsync(ct);
        return true;
    }

    /// <summary>
    /// Ten seconds, then twice as long each time, to an hour at most.
    /// </summary>
    internal static TimeSpan RetryAfter(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(3600, 10 * Math.Pow(2, Math.Max(0, attempts - 1))));

    [LoggerMessage(Level = LogLevel.Error, Message = "Looking for alerts to make failed")]
    private static partial void LookFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Making the alert for {EventType} {EventId} failed (attempt {Attempts}); it is tried again in {Wait}")]
    private static partial void MakingFailed(ILogger logger, Exception ex, string eventType, Guid eventId, int attempts, TimeSpan wait);

    [LoggerMessage(Level = LogLevel.Error, Message = "The alert for {EventType} {EventId} was given up on after {Attempts} attempts; its followers aren't told")]
    private static partial void GivenUp(ILogger logger, Exception ex, string eventType, Guid eventId, int attempts);
}
