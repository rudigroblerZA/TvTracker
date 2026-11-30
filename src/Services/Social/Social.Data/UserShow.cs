namespace Social.Data;

/// <summary>
/// A user's relation to a show, from Tracking's and Ratings' events and snapshots: followed, rated.
/// </summary>
public class UserShow
{
    public required string UserId { get; set; }
    public Guid ShowId { get; set; }
    public bool Followed { get; set; }
    public DateTime? FollowedAtUtc { get; set; }

    /// <summary>
    /// When Tracking sent the newest follow or unfollow applied here (the event's time, or a snapshot's): an older one
    /// that arrives late is left out. The row stays after an unfollow, so this holds for both.
    /// </summary>
    public DateTime FollowAsOfUtc { get; set; }

    /// <summary>
    /// Their show rating, 1-5.
    /// </summary>
    public int? Stars { get; set; }

    /// <summary>
    /// The same for the rating: when Ratings sent the newest rating or removal applied here.
    /// </summary>
    public DateTime StarsAsOfUtc { get; set; }
}
