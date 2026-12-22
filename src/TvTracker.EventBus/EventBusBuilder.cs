using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace TvTracker.EventBus;

public interface IEventBusBuilder
{
    IServiceCollection Services { get; }
}

public sealed class EventBusBuilder(IServiceCollection services) : IEventBusBuilder
{
    public IServiceCollection Services { get; } = services;
}

/// <summary>
/// Maps routing keys (event type names) to event types for the events a service subscribes to.
/// </summary>
public sealed class EventBusSubscriptionInfo
{
    public Dictionary<string, Type> EventTypes { get; } = [];
}

public static class EventName
{
    /// <summary>
    /// The routing key used on the bus: the event type's name.
    /// </summary>
    public static string For(Type eventType) => eventType.Name;
}

/// <summary>
/// How an event is written as JSON: on the bus, in the outbox, and wherever else one is set down to be read again.
/// </summary>
public static class EventJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
