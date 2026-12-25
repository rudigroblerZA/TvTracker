namespace TvTracker.EventBus;

public interface IEventBus
{
    Task PublishAsync(IntegrationEvent e, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where events this service couldn't handle are kept, to be replayed to it once the cause is fixed. The bus puts those
/// its handlers fail at there itself; this is for an event a handler set down for later, and the later work gave up on.
/// </summary>
public interface IDeadLetters
{
    /// <summary>
    /// Returns once it is kept, and throws when it couldn't be. A replay delivers it to this service alone, as it was.
    /// </summary>
    /// <param name="eventName">The event's <see cref="EventName"/>.</param>
    /// <param name="content">The event as <see cref="EventJson"/> wrote it.</param>
    Task AddAsync(string eventName, Guid eventId, string content, int attempts, string reason, CancellationToken ct = default);
}

/// <summary>
/// Handles one event type. A class may handle several event types by implementing this interface more than once.
/// </summary>
public interface IIntegrationEventHandler<in TEvent> where TEvent : IntegrationEvent
{
    Task HandleAsync(TEvent e, CancellationToken ct = default);
}

/// <summary>
/// Non-generic handler the bus dispatches to; created by <see cref="Microsoft.Extensions.DependencyInjection.EventBusBuilderExtensions.AddSubscription{TEvent, THandler}"/>.
/// </summary>
public interface IIntegrationEventHandler
{
    Task HandleAsync(IntegrationEvent e, CancellationToken ct = default);
}

internal sealed class IntegrationEventHandlerAdapter<TEvent>(IIntegrationEventHandler<TEvent> inner) : IIntegrationEventHandler
    where TEvent : IntegrationEvent
{
    public Task HandleAsync(IntegrationEvent e, CancellationToken ct = default) =>
        inner.HandleAsync((TEvent)e, ct);
}
