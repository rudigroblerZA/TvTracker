namespace Recommendations.Data;

/// <summary>
/// An episode a member watched, from Tracking's events and daily snapshot. Kept so that <see cref="UserShowSignal.EpisodesWatched"/>
/// counts each episode once: an event delivered again, or one for an episode already counted, adds no row and so nothing
/// to the count.
/// </summary>
public class UserWatch
{
    public required string UserId { get; set; }
    public Guid EpisodeId { get; set; }
    public Guid ShowId { get; set; }

    /// <summary>
    /// When Tracking heard of it (the event's time, or the snapshot's), never this service's clock: an unwatch sent
    /// before it doesn't remove it, and a snapshot taken before it doesn't either.
    /// </summary>
    public DateTime RecordedAtUtc { get; set; }
}
