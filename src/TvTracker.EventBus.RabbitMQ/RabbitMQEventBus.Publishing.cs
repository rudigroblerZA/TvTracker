using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace TvTracker.EventBus.RabbitMQ;

public sealed partial class RabbitMQEventBus
{
    public async Task PublishAsync(IntegrationEvent @event, CancellationToken cancellationToken = default)
    {
        var routingKey = EventName.For(@event.GetType());
        using var activity = ActivitySource.StartActivity($"publish {routingKey}", ActivityKind.Producer);

        // Opening a channel per publish and declaring the exchange each time cost three round trips per event inside
        // every write request, so channels come from a small pool (one publish at a time each) and the exchange is
        // declared once per connection.
        await EnsureExchangeAsync(await GetConnectionAsync(cancellationToken), cancellationToken);

        var body = JsonSerializer.SerializeToUtf8Bytes(@event, @event.GetType(), JsonOptions);
        var properties = new BasicProperties
        {
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = @event.Id.ToString(),
            Type = routingKey,
            ContentType = "application/json"
        };

        await PublishPooledAsync(_publishChannels, channelOptions: null, ExchangeName, routingKey, mandatory: false, properties, body,
            cancellationToken);

        Published(logger, routingKey, @event.Id);
    }

    /// <summary>
    /// A confirmed publish for the consumer, given <see cref="ForwardTimeout"/>; a timeout throws, and the caller nacks.
    /// </summary>
    private async Task ForwardAsync(string queue, BasicProperties properties, ReadOnlyMemory<byte> body)
    {
        using var timeout = new CancellationTokenSource(ForwardTimeout);
        await PublishConfirmedAsync(queue, properties, body, timeout.Token);
    }

    /// <summary>
    /// A persistent copy of a message's properties (id, type, content type, correlation, timestamp and headers), with its
    /// headers changed by <paramref name="editHeaders"/>. Forwarding and replaying share it, so neither drops a property
    /// the other keeps.
    /// </summary>
    private static BasicProperties CopyProperties(IReadOnlyBasicProperties source, string? type, Action<Dictionary<string, object?>> editHeaders)
    {
        var headers = source.Headers is { } existing ? new Dictionary<string, object?>(existing) : [];
        editHeaders(headers);
        return new BasicProperties
        {
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = source.MessageId,
            Type = type ?? source.Type,
            ContentType = source.ContentType ?? "application/json",
            CorrelationId = source.CorrelationId,
            Timestamp = source.Timestamp,
            Headers = headers
        };
    }

    /// <summary>
    /// Publishes to a queue by name and waits for the broker to confirm it stored the message. Mandatory, so a queue that
    /// doesn't exist (a renamed service) is an error rather than a silent drop. The original is acked only after this, so
    /// a failure at the broker (a memory or disk alarm, a closed connection) can't lose the event between the two.
    /// </summary>
    private Task PublishConfirmedAsync(string queue, BasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken) =>
        PublishPooledAsync(_confirmChannels, ConfirmedChannel, exchange: "", queue, mandatory: true, properties, body, cancellationToken);

    /// <summary>
    /// Publishes on a channel rented from <paramref name="pool"/> (made with <paramref name="channelOptions"/> when the pool
    /// has no open one), returned afterwards, or disposed if the publish threw.
    /// </summary>
    private async Task PublishPooledAsync(ConcurrentBag<IChannel> pool, CreateChannelOptions? channelOptions, string exchange,
        string routingKey, bool mandatory, BasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        IChannel? channel = null;
        while (channel is null && pool.TryTake(out var pooled))
        {
            if (pooled.IsOpen)
            {
                channel = pooled;
            }
            else
            {
                await pooled.DisposeAsync();
            }
        }
        channel ??= await connection.CreateChannelAsync(channelOptions, cancellationToken);

        try
        {
            await channel.BasicPublishAsync(exchange, routingKey, mandatory, properties, body, cancellationToken);
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
        if (channel.IsOpen && pool.Count < MaxIdlePublishChannels)
        {
            pool.Add(channel);
        }
        else
        {
            await channel.DisposeAsync();
        }
    }
}
