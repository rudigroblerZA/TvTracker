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
    /// The queues of services that became part of another, each with the queue of the service it is now part of. It is
    /// the same in every service, because two things go by it:
    /// <list type="bullet">
    /// <item><b>Taking over:</b> when a service starts, what still waits in a queue that became part of its own, for
    /// an event it subscribes to, is moved to its own queue, and the old queue is deleted: an event sent while the old
    /// service was already stopped is handled, not lost.</item>
    /// <item><b>Replaying dead letters:</b> whichever service replays them sends a letter that failed in an old queue
    /// to the queue that took it over, its own or not.</item>
    /// </list>
    /// </summary>
    public Dictionary<string, string> MergedQueues { get; set; } = new()
    {
        ["Tracking.API"] = "Catalog.API",
        ["Ratings.API"] = "Catalog.API",
        ["Notifications.API"] = "Social.API"
    };

    public ushort PrefetchCount { get; set; } = 10;

    /// <summary>
    /// How long a failed message waits before each retry; after the last it goes to the dead-letter queue. Each delay is
    /// a queue of its own (<c>{queue}.retry.{delay}</c>), so changing one declares a new queue rather than altering one.
    /// </summary>
    public TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];
}
