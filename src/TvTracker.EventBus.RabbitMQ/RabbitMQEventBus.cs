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

/// <summary>
/// Publishes events to a direct exchange (routing key = event type name) and consumes this service's queue.
/// <list type="bullet">
/// <item><b>Delayed retries:</b> a message whose handler throws is acked and republished to a retry queue
/// (<see cref="RabbitMQEventBusOptions.RetryDelays"/>: 1 s, 10 s, 60 s) whose TTL dead-letters it back to this
/// service's queue alone, counting attempts in <see cref="AttemptHeader"/>. The original is acked only once the broker
/// has confirmed the copy (publisher confirms), so nothing is lost between the two. Before, it was requeued once at once and then
/// dropped, so a database hiccup of a few hundred milliseconds could lose an event for good.</item>
/// <item><b>Dead letters:</b> after the last retry, or at once when it can't be read, a message goes to
/// <see cref="DeadLetterQueue"/>, one queue shared by every service, with the queue it came from
/// (<see cref="QueueHeader"/>) and the error. <see cref="ReplayDeadLettersAsync"/> sends them back to that queue only,
/// so other subscribers don't see the event twice.</item>
/// <item><b>Order:</b> a retried event arrives after later ones. Handlers already cope (the inbox, and newest-wins
/// copies such as Social's shared lists), since redeliveries were never ordered either.</item>
/// </list>
/// </summary>
public sealed partial class RabbitMQEventBus(
    ILogger<RabbitMQEventBus> logger,
    IServiceProvider serviceProvider,
    IConfiguration configuration,
    IOptions<RabbitMQEventBusOptions> options,
    IOptions<EventBusSubscriptionInfo> subscriptionInfo) : IEventBus, IDeadLetters, IHostedService, IAsyncDisposable
{
    public const string ExchangeName = "tvtracker_event_bus";

    /// <summary>
    /// The queue every service's undeliverable messages end up in.
    /// </summary>
    public const string DeadLetterQueue = "tvtracker_dead_letters";

    /// <summary>
    /// Retries so far, on a message in or back from a retry queue.
    /// </summary>
    public const string AttemptHeader = "x-tvtracker-attempt";

    /// <summary>
    /// On a dead letter: the queue it was taken from, which a replay sends it back to.
    /// </summary>
    public const string QueueHeader = "x-tvtracker-queue";

    /// <summary>
    /// On a dead letter: the last error, cut to <see cref="MaxErrorLength"/> characters.
    /// </summary>
    public const string ErrorHeader = "x-tvtracker-error";

    private const int MaxErrorLength = 1000;

    internal static readonly ActivitySource ActivitySource = new("TvTracker.EventBus");

    /// <summary>
    /// Channels kept open between publishes, at most this many per pool.
    /// </summary>
    private const int MaxIdlePublishChannels = 8;

    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly ConcurrentBag<IChannel> _publishChannels = [];

    /// <summary>
    /// Channels with publisher confirms, for forwarding and replaying: the original is acked only once the copy is stored.
    /// </summary>
    private readonly ConcurrentBag<IChannel> _confirmChannels = [];
    private IConnection? _exchangeDeclaredOn;
    private readonly CancellationTokenSource _stopping = new();
    private IConnection? _connection;
    private IChannel? _consumerChannel;
    private Task? _consumerTask;
    private string? _consumerTag;

    /// <summary>
    /// How long a retry or dead-letter copy may wait for the broker's confirm. Past it (a memory or disk alarm blocks
    /// publishes), the original goes back to RabbitMQ's redelivery instead of holding the consumer.
    /// </summary>
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// True once this service's queue is declared, bound and being consumed (or it has no subscriptions).
    /// </summary>
    public bool IsReady => subscriptionInfo.Value.EventTypes.Count == 0 || _consumerChannel is { IsOpen: true };

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (subscriptionInfo.Value.EventTypes.Count == 0)
        {
            NoSubscriptions(logger);
            return Task.CompletedTask;
        }

        // RabbitMQ may still be starting; keep retrying in the background so the service can start.
        // Not the start-up token: the consumer outlives start-up and is stopped by its own (_stopping).
        _consumerTask = Task.Run(() => StartConsumingWithRetryAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Stop deliveries first, so a message nacked back during shutdown isn't redelivered to this consumer at once.
        if (_consumerChannel is { IsOpen: true } channel && _consumerTag is { } tag)
        {
            try { await channel.BasicCancelAsync(tag, cancellationToken: cancellationToken); }
            catch (Exception ex) { CancelFailed(logger, ex); }
        }
        await _stopping.CancelAsync();
        if (_consumerTask is not null)
        {
            try { await _consumerTask; } catch (OperationCanceledException) { }
        }
    }

    private async Task StartConsumingWithRetryAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(2);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await StartConsumingAsync(cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ConsumeStartFailed(logger, ex, delay);
                await Task.Delay(delay, cancellationToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
            }
        }
    }

    /// <summary>
    /// The queues of services that no longer exist (Research was removed; Recommendations became part of Analytics). Each service that starts deletes them (deleting one that isn't
    /// there does nothing); a name comes off this list once every deployment has started without it.
    /// </summary>
    public static readonly IReadOnlyList<string> RetiredQueues = ["Research.API", "Recommendations.API"];

    private async Task StartConsumingAsync(CancellationToken cancellationToken)
    {
        var queueName = QueueName();
        var connection = await GetConnectionAsync(cancellationToken);
        var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(ExchangeName, ExchangeType.Direct, durable: true, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        foreach (var delay in options.Value.RetryDelays)
        {
            // A message waits out the queue's TTL, then the default exchange routes it back to this service's queue only.
            await channel.QueueDeclareAsync(RetryQueueName(queueName, delay), durable: true, exclusive: false, autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    ["x-message-ttl"] = (int)delay.TotalMilliseconds,
                    ["x-dead-letter-exchange"] = "",
                    ["x-dead-letter-routing-key"] = queueName
                }, cancellationToken: cancellationToken);
        }

        foreach (var eventName in subscriptionInfo.Value.EventTypes.Keys)
        {
            await channel.QueueBindAsync(queueName, ExchangeName, eventName, cancellationToken: cancellationToken);
        }

        // After this queue is bound, so an event sent from here on is in it whatever happens to the old ones.
        foreach (var merged in options.Value.MergedQueues.Where(m => m.Value == queueName).Select(m => m.Key))
        {
            await TakeOverAsync(connection, channel, merged, cancellationToken);
        }

        // A removed service's queues stay bound and fill for good with nobody reading them: take them away.
        foreach (var retired in RetiredQueues)
        {
            await channel.QueueDeleteAsync(retired, ifUnused: false, ifEmpty: false, cancellationToken: cancellationToken);
            foreach (var delay in options.Value.RetryDelays)
            {
                await channel.QueueDeleteAsync(RetryQueueName(retired, delay), ifUnused: false, ifEmpty: false, cancellationToken: cancellationToken);
            }
        }

        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: options.Value.PrefetchCount, global: false, cancellationToken: cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += OnMessageReceivedAsync;

        _consumerTag = await channel.BasicConsumeAsync(queueName, autoAck: false, consumer: consumer, cancellationToken: cancellationToken);

        _consumerChannel = channel;
        Consuming(logger, queueName, subscriptionInfo.Value.EventTypes.Count);
    }

    /// <summary>
    /// Moves what waits in the queues of <paramref name="merged"/>, a service that is now part of this one, into this
    /// service's queue, and deletes them. Only events this service subscribes to are moved; the rest were for parts of
    /// the old service that are gone. The retry queues go first: a message that leaves one while this runs lands in
    /// the main queue, which is emptied last. A copy is confirmed before the original is acked, so a failure between
    /// the two leaves the event in both, and the handlers' inbox makes the second a no-op.
    /// </summary>
    private async Task TakeOverAsync(IConnection connection, IChannel channel, string merged, CancellationToken cancellationToken)
    {
        string[] queues = [.. options.Value.RetryDelays.Select(delay => RetryQueueName(merged, delay)), merged];
        foreach (var queue in queues)
        {
            if (!await QueueExistsAsync(connection, queue, cancellationToken))
            {
                continue;
            }

            var moved = 0;
            while (await channel.BasicGetAsync(queue, autoAck: false, cancellationToken) is { } message)
            {
                var eventName = string.IsNullOrEmpty(message.BasicProperties.Type) ? message.RoutingKey : message.BasicProperties.Type;
                if (subscriptionInfo.Value.EventTypes.ContainsKey(eventName))
                {
                    await ForwardAsync(QueueName(), CopyProperties(message.BasicProperties, eventName, _ => { }), message.Body, cancellationToken);
                    moved++;
                }
                await channel.BasicAckAsync(message.DeliveryTag, multiple: false, cancellationToken);
            }
            await channel.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false, cancellationToken: cancellationToken);
            TookOver(logger, queue, moved);
        }
    }

    /// <summary>
    /// Whether the broker has <paramref name="queue"/>. Asked on a channel of its own: asking for a queue that isn't
    /// there closes the channel that asked.
    /// </summary>
    private static async Task<bool> QueueExistsAsync(IConnection connection, string queue, CancellationToken cancellationToken)
    {
        await using var asking = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        try
        {
            await asking.QueueDeclarePassiveAsync(queue, cancellationToken);
            return true;
        }
        catch (global::RabbitMQ.Client.Exceptions.OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 404)
        {
            return false;
        }
    }

    private async Task OnMessageReceivedAsync(object sender, BasicDeliverEventArgs args)
    {
        var channel = _consumerChannel ?? ((AsyncEventingBasicConsumer)sender).Channel;
        // A message back from a retry queue carries the queue's name as its routing key, so the event's name is read from
        // its type (set on every publish), and from the routing key for anything published before that.
        var eventName = string.IsNullOrEmpty(args.BasicProperties.Type) ? args.RoutingKey : args.BasicProperties.Type;
        var attempt = ReadInt(args.BasicProperties.Headers, AttemptHeader);
        using var activity = ActivitySource.StartActivity($"process {eventName}", ActivityKind.Consumer);

        IntegrationEvent? @event = null;
        Exception? failure = null;
        string? unreadable = null;
        try
        {
            if (subscriptionInfo.Value.EventTypes.TryGetValue(eventName, out var eventType))
            {
                try
                {
                    @event = (IntegrationEvent?)JsonSerializer.Deserialize(args.Body.Span, eventType, EventJson.Options);
                }
                catch (JsonException ex)
                {
                    unreadable = ex.Message;
                }

                if (@event is null)
                {
                    // Unreadable now means unreadable on every retry.
                    unreadable ??= "null body";
                }
                else
                {
                    await using var scope = serviceProvider.CreateAsyncScope();
                    foreach (var handler in scope.ServiceProvider.GetKeyedServices<IIntegrationEventHandler>(eventType))
                    {
                        await handler.HandleAsync(@event, _stopping.Token);
                    }
                }
            }
            else
            {
                NoSubscription(logger, eventName);
            }
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // Shutting down mid-handler: put it back for the next start, without counting an attempt.
            await TrySettleAsync(channel, args, eventName, ack: false, requeue: true);
            return;
        }
        catch (Exception ex)
        {
            failure = ex;
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
        }

        if (failure is null && unreadable is null)
        {
            // Outside the handlers' try: an ack that fails (the channel closed) isn't a handler failure. The broker then
            // redelivers the message, and the inbox makes that a no-op.
            await TrySettleAsync(channel, args, eventName, ack: true, requeue: false);
            return;
        }

        try
        {
            var delays = options.Value.RetryDelays;
            if (unreadable is not null)
            {
                await DeadLetterAsync(args, eventName, attempt, $"Could not deserialize {eventName}: {unreadable}");
                DeserializationFailed(logger, eventName,
                    args.BasicProperties.MessageId, unreadable, DeadLetterQueue);
            }
            else if (attempt < delays.Length)
            {
                await RetryAsync(args, eventName, attempt + 1, delays[attempt]);
                HandlingRetry(logger, failure,
                    eventName, @event?.Id, attempt + 1, delays[attempt]);
            }
            else
            {
                await DeadLetterAsync(args, eventName, attempt, failure!.ToString());
                HandlingFailed(logger, failure,
                    eventName, @event?.Id, attempt + 1, DeadLetterQueue);
            }
        }
        catch (Exception forwardError)
        {
            // Couldn't park it (the broker didn't confirm the copy): fall back to RabbitMQ's own redelivery rather than
            // lose it at once.
            var requeue = !args.Redelivered;
            ForwardFailed(logger, forwardError, eventName, requeue);
            await TrySettleAsync(channel, args, eventName, ack: false, requeue: requeue);
            return;
        }
        // The broker has confirmed the copy, so the original can go.
        await TrySettleAsync(channel, args, eventName, ack: true, requeue: false);
    }

    /// <summary>
    /// Acks or nacks a delivery; on a closed channel the broker redelivers it anyway, so a failure is only logged.
    /// </summary>
    private async Task TrySettleAsync(IChannel channel, BasicDeliverEventArgs args, string eventName, bool ack, bool requeue)
    {
        try
        {
            if (ack)
            {
                await channel.BasicAckAsync(args.DeliveryTag, multiple: false);
            }
            else
            {
                await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: requeue);
            }
        }
        catch (Exception ex)
        {
            SettleFailed(logger, ex, ack ? "ack" : "nack", eventName);
        }
    }

    /// <summary>
    /// Republishes a received message to this service's retry queue for <paramref name="delay"/>, with the attempt count.
    /// </summary>
    private Task RetryAsync(BasicDeliverEventArgs args, string eventName, int attempt, TimeSpan delay) =>
        ForwardAsync(RetryQueueName(QueueName(), delay),
            CopyProperties(args.BasicProperties, eventName, headers => headers[AttemptHeader] = attempt), args.Body);

    /// <summary>
    /// Republishes a received message to the shared dead letters, with the attempts, the queue it came from and the error.
    /// </summary>
    private Task DeadLetterAsync(BasicDeliverEventArgs args, string eventName, int attempt, string error) =>
        ForwardAsync(DeadLetterQueue, DeadLetterProperties(args.BasicProperties, eventName, attempt, error), args.Body);

    private BasicProperties DeadLetterProperties(IReadOnlyBasicProperties source, string eventName, int attempt, string error) =>
        CopyProperties(source, eventName, headers =>
        {
            headers[AttemptHeader] = attempt;
            headers[QueueHeader] = QueueName();
            headers[ErrorHeader] = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
        });

    [LoggerMessage(Level = LogLevel.Information, Message = "No event subscriptions registered; not consuming")]
    private static partial void NoSubscriptions(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Couldn't cancel the consumer")]
    private static partial void CancelFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not start consuming from RabbitMQ; retrying in {Delay}")]
    private static partial void ConsumeStartFailed(ILogger logger, Exception exception, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Information, Message = "Consuming queue {Queue} for {Count} event types")]
    private static partial void Consuming(ILogger logger, string queue, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Took over queue {Queue}: {Moved} waiting events moved to this service's queue, and the queue deleted")]
    private static partial void TookOver(ILogger logger, string queue, int moved);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No subscription for {EventName}")]
    private static partial void NoSubscription(ILogger logger, string eventName);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not deserialize {EventName} {MessageId} ({Reason}); sent to {DeadLetters}")]
    private static partial void DeserializationFailed(ILogger logger, string eventName, string? messageId, string reason, string deadLetters);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Error handling {EventName} {EventId} (attempt {Attempt}); retrying in {Delay}")]
    private static partial void HandlingRetry(ILogger logger, Exception? exception, string eventName, Guid? eventId, int attempt, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error handling {EventName} {EventId} after {Attempts} attempts; sent to {DeadLetters}")]
    private static partial void HandlingFailed(ILogger logger, Exception? exception, string eventName, Guid? eventId, int attempts, string deadLetters);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't forward failed {EventName}; requeue: {Requeue}")]
    private static partial void ForwardFailed(ILogger logger, Exception exception, string eventName, bool requeue);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't {Settle} {EventName}; RabbitMQ will redeliver it")]
    private static partial void SettleFailed(ILogger logger, Exception exception, string settle, string eventName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Published {EventName} {EventId}")]
    private static partial void Published(ILogger logger, string eventName, Guid eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dead letter for {Queue} wasn't accepted (is the queue gone?); kept")]
    private static partial void DeadLetterRejected(ILogger logger, Exception exception, string queue);

    [LoggerMessage(Level = LogLevel.Information, Message = "Replayed dead letters: {Replayed}")]
    private static partial void DeadLettersReplayed(ILogger logger, Dictionary<string, int> replayed);

    private static readonly CreateChannelOptions ConfirmedChannel =
        new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);

    /// <summary>
    /// In a replay's result: letters left in the dead letters, with no queue to go back to.
    /// </summary>
    public const string KeptKey = "(kept)";

    public static string RetryQueueName(string queue, TimeSpan delay) =>
        $"{queue}.retry.{delay.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}s";

    /// <summary>
    /// The attempt header, which only this class writes (an int; the broker hands it back as one).
    /// </summary>
    private static int ReadInt(IDictionary<string, object?>? headers, string name) =>
        headers?.TryGetValue(name, out var value) == true && value is int i ? i : 0;

    /// <summary>
    /// A string header, which the broker hands back as UTF-8 bytes.
    /// </summary>
    private static string? ReadString(IDictionary<string, object?>? headers, string name) =>
        headers?.TryGetValue(name, out var value) == true && value is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) : null;

    private string QueueName()
    {
        var name = options.Value.SubscriptionClientName;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("RabbitMQEventBusOptions.SubscriptionClientName must be set.");
        }
        return name;
    }

    private async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            var connectionString = configuration.GetConnectionString(options.Value.ConnectionName)
                ?? throw new InvalidOperationException($"Missing connection string '{options.Value.ConnectionName}'.");

            var factory = new ConnectionFactory
            {
                Uri = new Uri(connectionString),
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    /// <summary>
    /// Declares the exchange once per connection.
    /// </summary>
    private async Task EnsureExchangeAsync(IConnection connection, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(_exchangeDeclaredOn, connection))
        {
            await using var declare = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await declare.ExchangeDeclareAsync(ExchangeName, ExchangeType.Direct, durable: true, cancellationToken: cancellationToken);
            _exchangeDeclaredOn = connection;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping.Dispose();
        while (_publishChannels.TryTake(out var channel) || _confirmChannels.TryTake(out channel))
        {
            await channel.DisposeAsync();
        }
        if (_consumerChannel is not null)
        {
            await _consumerChannel.DisposeAsync();
        }
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
        _connectionLock.Dispose();
    }
}
