namespace TvTracker.EventBus.RabbitMQ;

public sealed class RabbitMQEventBusOptions
{
    /// <summary>
    /// Name of the connection string Aspire injects (the RabbitMQ resource name).
    /// </summary>
    public string ConnectionName { get; set; } = "eventbus";

    /// <summary>
    /// Queue for this service. Each service has its own queue bound to the events it subscribes to.
    /// </summary>
    public string SubscriptionClientName { get; set; } = "";

    /// <summary>
    /// The queues of services that became part of another, each with the queue of the service it is now part of; what
    /// the application gave <c>AddRabbitMQEventBus</c>, the same in every service. A service starting takes over what
    /// waits in a queue that became part of its own, and a dead letter from an old queue is replayed to the queue that
    /// took it over.
    /// </summary>
    public IReadOnlyDictionary<string, string> MergedQueues { get; set; } = new Dictionary<string, string>();

    public ushort PrefetchCount { get; set; } = 10;

    /// <summary>
    /// How long a failed message waits before each retry; after the last it goes to the dead-letter queue. Each delay is
    /// a queue of its own (<c>{queue}.retry.{delay}</c>), so changing one declares a new queue rather than altering one.
    /// </summary>
    public TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];
}
