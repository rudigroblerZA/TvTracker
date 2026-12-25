using RabbitMQ.Client;

namespace TvTracker.EventBus.RabbitMQ;

public sealed partial class RabbitMQEventBus
{
    public async Task AddAsync(string eventName, Guid eventId, string content, int attempts, string reason, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ForwardTimeout);
        await PublishConfirmedAsync(DeadLetterQueue,
            DeadLetterProperties(new BasicProperties { MessageId = eventId.ToString() }, eventName, attempts, reason),
            System.Text.Encoding.UTF8.GetBytes(content), timeout.Token);
    }

    /// <summary>
    /// The dead-letter queue's depth, or null before any service has declared it (the broker closes the channel then).
    /// </summary>
    private static async Task<uint?> DeadLettersDeclaredAsync(IChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            return (await channel.QueueDeclarePassiveAsync(DeadLetterQueue, cancellationToken)).MessageCount;
        }
        catch (global::RabbitMQ.Client.Exceptions.OperationInterruptedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Messages waiting in the shared dead-letter queue (0 before any service has declared it: nothing has failed).
    /// </summary>
    public async Task<uint> DeadLetterCountAsync(CancellationToken cancellationToken = default)
    {
        await using var channel = await (await GetConnectionAsync(cancellationToken)).CreateChannelAsync(cancellationToken: cancellationToken);
        return await DeadLettersDeclaredAsync(channel, cancellationToken) ?? 0;
    }

    /// <summary>
    /// Sends up to <paramref name="max"/> dead letters back to the queue each came from, with a fresh attempt count, and
    /// says how many went to each. A letter from a service that became part of another
    /// (<see cref="RabbitMQEventBusOptions.MergedQueues"/>) goes to that other's queue, this service's or not: its own
    /// was deleted in the takeover, and that service now does what it failed at. A letter without its queue, or whose queue is gone (the
    /// broker returns it), stays in the dead letters and is counted under <see cref="KeptKey"/>.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, int>> ReplayDeadLettersAsync(int max, CancellationToken cancellationToken = default)
    {
        var replayed = new Dictionary<string, int>();
        var kept = new List<ulong>();
        await using var channel = await (await GetConnectionAsync(cancellationToken)).CreateChannelAsync(cancellationToken: cancellationToken);
        if (await DeadLettersDeclaredAsync(channel, cancellationToken) is null)
        {
            return replayed;
        }

        for (var i = 0; i < max; i++)
        {
            var letter = await channel.BasicGetAsync(DeadLetterQueue, autoAck: false, cancellationToken);
            if (letter is null)
            {
                break;
            }
            if (ReadString(letter.BasicProperties.Headers, QueueHeader) is not { Length: > 0 } queue)
            {
                kept.Add(letter.DeliveryTag);
                continue;
            }
            if (options.Value.MergedQueues.TryGetValue(queue, out var mergedInto))
            {
                queue = mergedInto;
            }

            var properties = CopyProperties(letter.BasicProperties, type: null, headers =>
            {
                headers.Remove(AttemptHeader);
                headers.Remove(QueueHeader);
                headers.Remove(ErrorHeader);
            });
            try
            {
                await PublishConfirmedAsync(queue, properties, letter.Body, cancellationToken);
            }
            catch (global::RabbitMQ.Client.Exceptions.PublishException ex)
            {
                DeadLetterRejected(logger, ex, queue);
                kept.Add(letter.DeliveryTag);
                continue;
            }
            await channel.BasicAckAsync(letter.DeliveryTag, multiple: false, cancellationToken);
            replayed[queue] = replayed.GetValueOrDefault(queue) + 1;
        }

        // Released only now, so the loop doesn't take the same letter again.
        foreach (var tag in kept)
        {
            await channel.BasicNackAsync(tag, multiple: false, requeue: true, cancellationToken);
        }
        if (kept.Count > 0)
        {
            replayed[KeptKey] = kept.Count;
        }
        DeadLettersReplayed(logger, replayed);
        return replayed;
    }
}
