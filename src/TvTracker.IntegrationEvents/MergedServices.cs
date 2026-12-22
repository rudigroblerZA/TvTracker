namespace TvTracker.IntegrationEvents;

/// <summary>
/// The services that became part of another, by their queues: each old queue with the queue of the service it is now
/// part of. Every service gives it to its event bus (<c>AddRabbitMQEventBus</c>), since two things go by it:
/// <list type="bullet">
/// <item><b>Taking over:</b> when a service starts, what still waits in a queue that became part of its own is moved
/// to its own queue, and the old queue is deleted.</item>
/// <item><b>Replaying dead letters:</b> whichever service replays them sends a letter that failed in an old queue to
/// the queue that took it over, its own or not.</item>
/// </list>
/// <c>scripts/deploy.sh</c> names the same services (<c>merged_services</c>) to stop their containers and drop their
/// databases; <c>MergedServicesTests</c> fails when the two lists differ.
/// </summary>
public static class MergedServices
{
    public static IReadOnlyDictionary<string, string> Queues { get; } = new Dictionary<string, string>
    {
        ["Tracking.API"] = "Catalog.API",
        ["Ratings.API"] = "Catalog.API",
        ["Notifications.API"] = "Social.API"
    };
}
