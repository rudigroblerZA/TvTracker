namespace Recommendations.Data;

/// <summary>
/// One user's relationship with one show: follow, episodes watched, rating.
/// </summary>
public class UserShowSignal
{
    public required string UserId { get; set; }
    public Guid ShowId { get; set; }
    public bool Followed { get; set; }
    public int EpisodesWatched { get; set; }
    public int? Rating { get; set; }
    /// <summary>
    /// When the owning service sent the newest event or snapshot that touched this signal (its time, not ours). For
    /// looking into a signal; what stands is decided by <see cref="FollowAsOfUtc"/> and <see cref="RatingAsOfUtc"/>.
    /// </summary>
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// When Tracking sent the newest follow or unfollow applied: an older one that arrives late is left out.
    /// </summary>
    public DateTime FollowAsOfUtc { get; set; }

    /// <summary>
    /// The same for the rating, from Ratings.
    /// </summary>
    public DateTime RatingAsOfUtc { get; set; }
}
