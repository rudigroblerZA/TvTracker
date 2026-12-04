namespace TvTracker.EventBus;

public interface IEventBus
{
    Task PublishAsync(IntegrationEvent e, CancellationToken cancellationToken = default);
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
