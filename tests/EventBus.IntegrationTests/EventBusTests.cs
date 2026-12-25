using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using TvTracker.EventBus;
using TvTracker.EventBus.RabbitMQ;

namespace EventBus.IntegrationTests;

/// <summary>
/// The bus as services use it: an event reaches each service that subscribed, a handler's failure is tried again after
/// a wait and then set aside in the dead letters, and a dead letter replayed goes back to the one service it failed in.
/// </summary>
public sealed class EventBusTests(RabbitMqServer server) : IAsyncLifetime
{
    private string connectionString = "";

    public async ValueTask InitializeAsync() => connectionString = await server.CreateVirtualHostAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task<StandInService> ServiceAsync(string name, Action<IEventBusBuilder>? subscribe = null) =>
        StandInService.StartAsync(connectionString, name, subscribe);

    private static void ToAired(IEventBusBuilder bus) => bus.AddSubscription<ShowAired, ShowAiredHandler>();

    /// <summary>
    /// The broker itself, for what no service does: putting a message somewhere by hand and reading the dead letters.
    /// </summary>
    private async Task<T> BrokerAsync<T>(Func<IChannel, Task<T>> use)
    {
        await using var connection = await new ConnectionFactory { Uri = new Uri(connectionString) }.CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        return await use(channel);
    }

    private sealed record Letter(string? MessageId, string Body, string? Queue, string? Error, int Attempt);

    private Task<Letter> ReadDeadLetterAsync() => BrokerAsync(async channel =>
    {
        var got = await channel.BasicGetAsync(RabbitMQEventBus.DeadLetterQueue, autoAck: false, Ct);
        Assert.NotNull(got);
        var headers = got.BasicProperties.Headers!;
        string? Text(string name) => headers.TryGetValue(name, out var value) && value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
        var letter = new Letter(got.BasicProperties.MessageId, Encoding.UTF8.GetString(got.Body.Span),
            Text(RabbitMQEventBus.QueueHeader), Text(RabbitMQEventBus.ErrorHeader), headers[RabbitMQEventBus.AttemptHeader] as int? ?? -1);
        // Left where it was.
        await channel.BasicNackAsync(got.DeliveryTag, multiple: false, requeue: true, Ct);
        return letter;
    });

    private static Task DeadLettersAsync(StandInService service, uint count) =>
        Wait.UntilAsync(async () => await service.Bus.DeadLetterCountAsync(Ct) == count, $"{count} dead letter(s)");

    [Fact]
    public async Task An_event_reaches_each_service_that_subscribed_to_it_once_and_no_other()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await using var social = await ServiceAsync("social", ToAired);
        await using var billing = await ServiceAsync("billing", bus => bus.AddSubscription<ShowCancelled, ShowCancelledHandler>());
        await using var catalog = await ServiceAsync("catalog");
        var aired = new ShowAired("Friends");

        await catalog.Bus.PublishAsync(aired, Ct);

        await Wait.UntilAsync(() => tracking.Heard.Events.Count == 1 && social.Heard.Events.Count == 1, "both subscribers to hear it");
        await Wait.ForStragglersAsync();
        // As it was sent, id and time included: the id is what a handler's inbox goes by.
        Assert.Equal([aired], tracking.Heard.Events);
        Assert.Equal([aired], social.Heard.Events);
        Assert.Empty(billing.Heard.Events);
        Assert.Equal(0u, await catalog.Bus.DeadLetterCountAsync(Ct));
    }

    [Fact]
    public async Task A_merged_services_waiting_events_are_handled_by_the_service_it_became_part_of()
    {
        // Ratings as it was: subscribed, then stopped with the queue left behind and still bound.
        var ratings = await ServiceAsync("ratings", ToAired);
        await ratings.StopAsync();
        await using var sync = await ServiceAsync("sync");
        var aired = new ShowAired("Friends");
        await sync.Bus.PublishAsync(aired, Ct);
        // One more, waiting out a retry: it would come back to the old queue.
        var retried = new ShowAired("Frasier");
        await BrokerAsync(async channel =>
        {
            await channel.BasicPublishAsync("", RabbitMQEventBus.RetryQueueName("ratings", StandInService.RetryDelays[1]), mandatory: true,
                new BasicProperties { Type = nameof(ShowAired), MessageId = retried.Id.ToString() },
                JsonSerializer.SerializeToUtf8Bytes(retried, JsonSerializerOptions.Web), Ct);
            return true;
        });

        await using var catalog = await StandInService.StartAsync(connectionString, "catalog", ToAired, merged: new() { ["ratings"] = "catalog" });

        await Wait.UntilAsync(() => catalog.Heard.Events.Count == 2, "the service it became part of to hear both");
        Assert.Equivalent(new[] { aired, retried }, catalog.Heard.Events);
        // The old queues are gone, so nothing fills them from here on.
        await BrokerAsync(async channel =>
        {
            await channel.QueueDeclareAsync("ratings", durable: false, exclusive: true, autoDelete: true, cancellationToken: Ct);
            return true;
        });
        await sync.Bus.PublishAsync(new ShowAired("Cheers"), Ct);
        await Wait.UntilAsync(() => catalog.Heard.Events.Count == 3, "the next event to be heard once");
        await Wait.ForStragglersAsync();
        Assert.Equal(3, catalog.Heard.Events.Count);
    }

    [Fact]
    public async Task A_removed_services_queue_is_taken_away_when_a_service_starts()
    {
        var retired = RabbitMQEventBus.RetiredQueues[0];
        await BrokerAsync(async channel =>
        {
            // As the removed service left it: durable, bound, and filling with events nobody reads.
            await channel.ExchangeDeclareAsync(RabbitMQEventBus.ExchangeName, ExchangeType.Direct, durable: true, cancellationToken: Ct);
            await channel.QueueDeclareAsync(retired, durable: true, exclusive: false, autoDelete: false, cancellationToken: Ct);
            await channel.QueueBindAsync(retired, RabbitMQEventBus.ExchangeName, nameof(ShowAired), cancellationToken: Ct);
            return true;
        });

        await using var catalog = await ServiceAsync("catalog");
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await catalog.Bus.PublishAsync(new ShowAired("Friends"), Ct);

        await Wait.UntilAsync(() => tracking.Heard.Events.Count == 1, "the subscriber to hear it");
        var left = await BrokerAsync(async channel =>
        {
            try
            {
                await channel.QueueDeclarePassiveAsync(retired, Ct);
                return true;
            }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException)
            {
                return false;
            }
        });
        Assert.False(left);
    }

    [Fact]
    public async Task A_service_that_was_down_hears_on_its_return_what_was_published_meanwhile()
    {
        await using var catalog = await ServiceAsync("catalog");
        var first = await ServiceAsync("tracking", ToAired);
        await first.DisposeAsync();

        await catalog.Bus.PublishAsync(new ShowAired("Friends"), Ct);

        await using var back = await ServiceAsync("tracking", ToAired);
        await Wait.UntilAsync(() => back.Heard.Events.Count == 1, "the returned service to hear it");
    }

    [Fact]
    public async Task A_handler_that_fails_is_given_the_event_again_after_a_wait()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        var deliveries = new List<DateTime>();
        tracking.Heard.OnDelivery = _ =>
        {
            deliveries.Add(DateTime.UtcNow);
            if (deliveries.Count == 1)
            {
                throw new InvalidOperationException("The database blinked.");
            }
        };
        var aired = new ShowAired("Friends");

        await tracking.Bus.PublishAsync(aired, Ct);

        await Wait.UntilAsync(() => tracking.Heard.Events.Count == 2, "the retry");
        await Wait.ForStragglersAsync();
        Assert.Equal([aired, aired], tracking.Heard.Events);
        // Not at once: after about the first delay (the broker's TTL, so not to the millisecond).
        Assert.True(deliveries[1] - deliveries[0] >= StandInService.RetryDelays[0] - TimeSpan.FromMilliseconds(50),
            $"Retried after {(deliveries[1] - deliveries[0]).TotalMilliseconds} ms.");
        Assert.Equal(0u, await tracking.Bus.DeadLetterCountAsync(Ct));
    }

    [Fact]
    public async Task A_handler_that_keeps_failing_is_tried_once_per_delay_and_then_the_event_is_set_aside()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await using var social = await ServiceAsync("social", ToAired);
        tracking.Heard.OnDelivery = _ => throw new InvalidOperationException("The table is gone.");
        var aired = new ShowAired("Friends");

        await tracking.Bus.PublishAsync(aired, Ct);

        await DeadLettersAsync(tracking, 1);
        await Wait.ForStragglersAsync();
        // The first delivery and one after each delay.
        Assert.Equal(1 + StandInService.RetryDelays.Length, tracking.Heard.Events.Count);
        // The service it worked in heard it once: a retry goes back to the failing service's queue alone.
        Assert.Single(social.Heard.Events);

        var letter = await ReadDeadLetterAsync();
        Assert.Equal((aired.Id.ToString(), "tracking", StandInService.RetryDelays.Length), (letter.MessageId, letter.Queue, letter.Attempt));
        Assert.Contains("The table is gone.", letter.Error);
        Assert.Contains("\"title\":\"Friends\"", letter.Body);
    }

    [Fact]
    public async Task A_message_that_cant_be_read_is_set_aside_at_once_without_a_retry()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);

        await BrokerAsync(async channel =>
        {
            await channel.BasicPublishAsync(RabbitMQEventBus.ExchangeName, nameof(ShowAired), mandatory: true,
                new BasicProperties { Type = nameof(ShowAired), MessageId = "garbled" }, "{ not json"u8.ToArray(), Ct);
            return true;
        });

        await DeadLettersAsync(tracking, 1);
        var letter = await ReadDeadLetterAsync();
        Assert.Equal(("garbled", "tracking", 0), (letter.MessageId, letter.Queue, letter.Attempt));
        Assert.StartsWith("Could not deserialize ShowAired", letter.Error);
        Assert.Empty(tracking.Heard.Events);
    }

    [Fact]
    public async Task A_replayed_dead_letter_goes_back_to_the_service_it_failed_in_and_to_no_other()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await using var social = await ServiceAsync("social", ToAired);
        tracking.Heard.OnDelivery = _ => throw new InvalidOperationException("The table is gone.");
        var aired = new ShowAired("Friends");
        await tracking.Bus.PublishAsync(aired, Ct);
        await DeadLettersAsync(tracking, 1);
        var failedDeliveries = tracking.Heard.Events.Count;

        // Mended, then replayed, from another service: the dead letters are shared.
        tracking.Heard.OnDelivery = null;
        var replayed = await social.Bus.ReplayDeadLettersAsync(max: 10, Ct);

        Assert.Equal(new Dictionary<string, int> { ["tracking"] = 1 }, replayed);
        await Wait.UntilAsync(() => tracking.Heard.Events.Count == failedDeliveries + 1, "the replayed event");
        await Wait.ForStragglersAsync();
        Assert.Equal(aired, tracking.Heard.Events[^1]);
        Assert.Single(social.Heard.Events);
        Assert.Equal(0u, await tracking.Bus.DeadLetterCountAsync(Ct));
    }

    [Fact]
    public async Task An_event_a_service_gave_up_on_later_is_replayed_to_it_as_it_was()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await using var social = await ServiceAsync("social", ToAired);
        var aired = new ShowAired("Friends");

        await tracking.Bus.AddAsync(nameof(ShowAired), aired.Id, JsonSerializer.Serialize(aired, EventJson.Options), attempts: 8, "The table is gone.", Ct);

        await DeadLettersAsync(tracking, 1);
        Assert.Empty(tracking.Heard.Events);
        Assert.Equal(new Dictionary<string, int> { ["tracking"] = 1 }, await social.Bus.ReplayDeadLettersAsync(max: 10, Ct));
        await Wait.UntilAsync(() => tracking.Heard.Events.Count == 1, "the replayed event");
        await Wait.ForStragglersAsync();
        Assert.Equal(aired, Assert.Single(tracking.Heard.Events));
        Assert.Empty(social.Heard.Events);
    }

    [Fact]
    public async Task A_replayed_event_that_fails_again_gets_its_retries_afresh()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        tracking.Heard.OnDelivery = _ => throw new InvalidOperationException("The table is gone.");
        await tracking.Bus.PublishAsync(new ShowAired("Friends"), Ct);
        await DeadLettersAsync(tracking, 1);
        var perRound = 1 + StandInService.RetryDelays.Length;
        Assert.Equal(perRound, tracking.Heard.Events.Count);

        await tracking.Bus.ReplayDeadLettersAsync(max: 10, Ct);

        await Wait.UntilAsync(() => tracking.Heard.Events.Count == 2 * perRound, "a second round of retries");
        await DeadLettersAsync(tracking, 1);
    }

    [Fact]
    public async Task A_dead_letter_with_nowhere_to_go_back_to_is_kept_and_only_as_many_as_asked_are_replayed()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await BrokerAsync(async channel =>
        {
            // One without the queue it came from, one from a service that no longer exists, two that can go back.
            foreach (var queue in new[] { null, "renamed-service", "tracking", "tracking" })
            {
                var body = "{\"title\":\"Friends\"}"u8.ToArray();
                var properties = new BasicProperties { Type = nameof(ShowAired), Headers = new Dictionary<string, object?>() };
                if (queue is not null)
                {
                    properties.Headers[RabbitMQEventBus.QueueHeader] = queue;
                }
                await channel.BasicPublishAsync("", RabbitMQEventBus.DeadLetterQueue, mandatory: true, properties, body, Ct);
            }
            return true;
        });
        await DeadLettersAsync(tracking, 4);

        var first = await tracking.Bus.ReplayDeadLettersAsync(max: 3, Ct);

        Assert.Equal(new Dictionary<string, int> { ["tracking"] = 1, [RabbitMQEventBus.KeptKey] = 2 }, first);
        await DeadLettersAsync(tracking, 3);

        var second = await tracking.Bus.ReplayDeadLettersAsync(max: 10, Ct);

        Assert.Equal(new Dictionary<string, int> { ["tracking"] = 1, [RabbitMQEventBus.KeptKey] = 2 }, second);
        await DeadLettersAsync(tracking, 2);
        await Wait.UntilAsync(() => tracking.Heard.Events.Count == 2, "the two that could go back");
    }

    [Fact]
    public async Task A_dead_letter_from_a_service_that_became_part_of_this_one_is_replayed_to_this_one()
    {
        await using var catalog = await StandInService.StartAsync(connectionString, "catalog", ToAired, merged: new() { ["ratings"] = "catalog" });
        await BrokerAsync(async channel =>
        {
            // It failed in Ratings before the merge; the takeover has since deleted Ratings' queue.
            var properties = new BasicProperties { Type = nameof(ShowAired), Headers = new Dictionary<string, object?> { [RabbitMQEventBus.QueueHeader] = "ratings" } };
            await channel.BasicPublishAsync("", RabbitMQEventBus.DeadLetterQueue, mandatory: true, properties, "{\"title\":\"Friends\"}"u8.ToArray(), Ct);
            return true;
        });
        await DeadLettersAsync(catalog, 1);

        var replayed = await catalog.Bus.ReplayDeadLettersAsync(max: 10, Ct);

        Assert.Equal(new Dictionary<string, int> { ["catalog"] = 1 }, replayed);
        await Wait.UntilAsync(() => catalog.Heard.Events.Count == 1, "the letter that was Ratings'");
        Assert.Equal("Friends", Assert.IsType<ShowAired>(catalog.Heard.Events[0]).Title);
        Assert.Equal(0u, await catalog.Bus.DeadLetterCountAsync(Ct));
    }

    [Fact]
    public async Task A_dead_letter_from_a_service_that_became_part_of_another_is_replayed_to_that_other()
    {
        // Catalog does the replaying; Notifications became part of Social, whose takeover deleted the old queue.
        var merged = new Dictionary<string, string> { ["notifications"] = "social" };
        await using var catalog = await StandInService.StartAsync(connectionString, "catalog", merged: merged);
        await using var social = await StandInService.StartAsync(connectionString, "social", ToAired, merged: merged);
        await BrokerAsync(async channel =>
        {
            var properties = new BasicProperties { Type = nameof(ShowAired), Headers = new Dictionary<string, object?> { [RabbitMQEventBus.QueueHeader] = "notifications" } };
            await channel.BasicPublishAsync("", RabbitMQEventBus.DeadLetterQueue, mandatory: true, properties, "{\"title\":\"Friends\"}"u8.ToArray(), Ct);
            return true;
        });
        await DeadLettersAsync(catalog, 1);

        var replayed = await catalog.Bus.ReplayDeadLettersAsync(max: 10, Ct);

        Assert.Equal(new Dictionary<string, int> { ["social"] = 1 }, replayed);
        await Wait.UntilAsync(() => social.Heard.Events.Count == 1, "the letter that was Notifications'");
        Assert.Empty(catalog.Heard.Events);
        Assert.Equal(0u, await catalog.Bus.DeadLetterCountAsync(Ct));
    }

    [Fact]
    public async Task Before_any_service_has_subscribed_there_are_no_dead_letters_to_count_or_replay()
    {
        await using var catalog = await ServiceAsync("catalog");

        Assert.True(catalog.Bus.IsReady);
        Assert.Equal(0u, await catalog.Bus.DeadLetterCountAsync(Ct));
        Assert.Empty(await catalog.Bus.ReplayDeadLettersAsync(max: 10, Ct));
        // And an event nobody subscribed to is published without complaint.
        await catalog.Bus.PublishAsync(new ShowAired("Friends"), Ct);
    }

    [Fact]
    public async Task Many_events_published_at_once_all_arrive()
    {
        await using var tracking = await ServiceAsync("tracking", ToAired);
        await using var catalog = await ServiceAsync("catalog");
        var titles = Enumerable.Range(1, 200).Select(n => $"Show {n}").ToList();

        await Task.WhenAll(titles.Select(title => catalog.Bus.PublishAsync(new ShowAired(title), Ct)));

        await Wait.UntilAsync(() => tracking.Heard.Events.Count == titles.Count, "all 200 events");
        Assert.Equal(titles.Order(), tracking.Heard.Events.Cast<ShowAired>().Select(e => e.Title).Order());
    }
}
