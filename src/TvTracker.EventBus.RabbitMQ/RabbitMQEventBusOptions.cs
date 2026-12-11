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
    /// The queues of services that became part of this one (Tracking and Ratings, now in Catalog). When this service
    /// starts, what still waits in them for an event this service subscribes to is moved to its own queue, and they
    /// are deleted: an event sent while the old service was already stopped is handled, not lost.
    /// </summary>
    public string[] TakesOverQueues { get; set; } = [];

    public ushort PrefetchCount { get; set; } = 10;

    /// <summary>
    /// How long a failed message waits before each retry; after the last it goes to the dead-letter queue. Each delay is
    /// a queue of its own (<c>{queue}.retry.{delay}</c>), so changing one declares a new queue rather than altering one.
    /// </summary>
    public TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];
}
