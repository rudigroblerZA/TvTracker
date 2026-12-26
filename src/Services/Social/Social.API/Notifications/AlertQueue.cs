using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
public sealed class AlertQueueHandler<TEvent>(SocialContext db, TimeProvider time, AlertSignal signal, AlertShows<TEvent> shows) : IIntegrationEventHandler<TEvent>
    where TEvent : IntegrationEvent
{
    public async Task HandleAsync(TEvent e, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var content = JsonSerializer.Serialize(e, EventJson.Options);
        var about = shows.Of(e).Distinct().ToArray();
        // One statement, the same done twice: an event heard again finds its row and adds nothing. Nor does one about
        // shows nobody here follows, which is most of the episodes that air.
        var added = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO notification_pending_alerts ("EventId", "EventType", "Content", "ReceivedAtUtc", "DueAtUtc", "Attempts")
            SELECT {e.Id}, {EventName.For(typeof(TEvent))}, {content}, {now}, {now}, 0
            WHERE EXISTS (SELECT 1 FROM user_shows WHERE "ShowId" = ANY({about}) AND "Followed")
            ON CONFLICT DO NOTHING
            """, ct);
        if (added > 0)
        {
            signal.Raise();
        }
    }
}

/// <summary>
/// Which shows' followers an event is for.
/// </summary>
public sealed record AlertShows<TEvent>(Func<TEvent, IEnumerable<Guid>> Of);

/// <summary>
/// Makes the alert of one kind of event from its row. Registered under the event's name.
/// </summary>
public sealed record AlertMaker(Func<IServiceProvider, PendingAlert, CancellationToken, Task> MakeAsync);

/// <summary>
/// Wakes <see cref="AlertFanOutWorker"/> when an alert is set down.
/// </summary>
public sealed class AlertSignal : WorkSignal;

/// <summary>
/// Wakes a worker when there is something for it, so it needn't wait for its next look. Each worker has one of its own.
/// </summary>
public abstract class WorkSignal : IDisposable
{
    private readonly SemaphoreSlim raised = new(0);

    /// <summary>
    /// Raised twice before the worker looks is raised once; two at the same instant cost it one look too many.
    /// </summary>
    public void Raise()
    {
        if (raised.CurrentCount == 0)
        {
            raised.Release();
        }
    }

    /// <summary>
    /// Returns when raised, or after <paramref name="atMost"/>.
    /// </summary>
    public Task WaitAsync(TimeSpan atMost, CancellationToken ct) => raised.WaitAsync(atMost, ct);

    public void Dispose()
    {
        raised.Dispose();
        GC.SuppressFinalize(this);
    }
}

public static class AlertQueue
{
    /// <summary>
    /// The alerts for a show's every follower, and the worker that makes them. A new kind is a line here.
    /// </summary>
    public static IEventBusBuilder AddShowAlerts(this IEventBusBuilder bus)
    {
        bus.Services.AddSingleton<AlertSignal>().AddHostedService<AlertFanOutWorker>();
        return bus
            .AddShowAlert<EpisodeAiredIntegrationEvent, CatalogNotificationHandlers>(e => [e.ShowId])
            .AddShowAlert<SeasonAnnouncedIntegrationEvent, CatalogNotificationHandlers>(e => [e.ShowId])
            .AddShowAlert<ShowStatusChangedIntegrationEvent, CatalogNotificationHandlers>(e => [e.ShowId])
            .AddShowAlert<SeasonVerdictIntegrationEvent, AnalyticsNotificationHandlers>(e => [e.ShowId])
            .AddShowAlert<CrossoverScheduledIntegrationEvent, CrossoverNotificationHandler>(e => e.Parts.Select(p => p.ShowId));
    }

    /// <summary>
    /// Has <typeparamref name="TEvent"/> set down as it is heard, and its alert made by <typeparamref name="THandler"/>
    /// afterwards: the one registration does both, so neither is without the other.
    /// </summary>
    private static IEventBusBuilder AddShowAlert<TEvent, THandler>(this IEventBusBuilder bus, Func<TEvent, IEnumerable<Guid>> shows)
        where TEvent : IntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        bus.Services.TryAddScoped<THandler>();
        bus.Services.AddSingleton(new AlertShows<TEvent>(shows));
        bus.Services.AddKeyedSingleton(EventName.For(typeof(TEvent)), new AlertMaker((services, alert, ct) =>
            services.GetRequiredService<THandler>().HandleAsync(
                JsonSerializer.Deserialize<TEvent>(alert.Content, EventJson.Options)
                    ?? throw new InvalidOperationException($"The {alert.EventType} set down as {alert.EventId} is empty."), ct)));
        return bus.AddSubscription<TEvent, AlertQueueHandler<TEvent>>();
    }
}

/// <summary>
/// Makes the alerts set down by <see cref="AlertQueueHandler{TEvent}"/>, oldest first, one at a time.
/// <list type="bullet">
/// <item><b>One at a time, even with several of this service running:</b> a row is claimed before its alert is made
/// (its due time moved on in one statement, which only one can win), and deleted when it is done.</item>
/// <item><b>A failure:</b> the row stays and comes due again after a wait that grows with each attempt. Followers told
/// before the failure aren't told again. After <see cref="MaxAttempts"/> the event goes to the dead letters, as one a
/// handler fails at does, and a replay sets it down afresh. The row goes only once the event is there.</item>
/// <item><b>Stopped half way:</b> the claim runs out after <see cref="ClaimedFor"/> and the row is taken up again.</item>
/// </list>
/// </summary>
public sealed partial class AlertFanOutWorker(IServiceScopeFactory scopes, AlertSignal signal, IDeadLetters deadLetters, TimeProvider time, ILogger<AlertFanOutWorker> logger) : BackgroundService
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
            // A kind unknown here, or a row that can't be read, throws: tried again and given up on as any failure is.
            await scope.ServiceProvider.GetRequiredKeyedService<AlertMaker>(alert.EventType).MakeAsync(scope.ServiceProvider, alert, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            var attempts = alert.Attempts + 1;
            if (attempts >= MaxAttempts && await TryDeadLetterAsync(alert, attempts, ex, ct))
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

    private async Task<bool> TryDeadLetterAsync(PendingAlert alert, int attempts, Exception failure, CancellationToken ct)
    {
        try
        {
            await deadLetters.AddAsync(alert.EventType, alert.EventId, alert.Content, attempts, failure.ToString(), ct);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            NotDeadLettered(logger, ex, alert.EventType, alert.EventId);
            return false;
        }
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

    [LoggerMessage(Level = LogLevel.Error, Message = "{EventType} {EventId} couldn't be put in the dead letters; its alert stays to be tried again")]
    private static partial void NotDeadLettered(ILogger logger, Exception ex, string eventType, Guid eventId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The alert for {EventType} {EventId} was given up on after {Attempts} attempts and is in the dead letters; its followers are told once it is replayed")]
    private static partial void GivenUp(ILogger logger, Exception ex, string eventType, Guid eventId, int attempts);
}
