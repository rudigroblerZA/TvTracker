namespace Social.API.Apis;

/// <param name="FollowsYou">They follow the caller (approved).</param>
/// <param name="Requested">The caller asked to follow this private profile and is waiting for approval.</param>
/// <param name="BlockedByYou">The caller blocked them (only ever true on the caller's block list).</param>
public record PersonDto(string UserId, string DisplayName, int Followers, int Following, bool IsFollowing, bool FollowsYou, bool IsYou,
    bool Private = false, bool Requested = false, bool BlockedByYou = false, string? Avatar = null);

/// <param name="Requests">Follow requests waiting for the caller's approval.</param>
public record MySocialDto(string UserId, string DisplayName, bool ShareActivity, int Followers, int Following, bool Private = false,
    int Requests = 0);

/// <summary>
/// Either setting may be left out (null) to keep it as it is.
/// </summary>
public record SocialSettings(bool? ShareActivity, bool? Private = null);

/// <param name="CanSee">False for a private profile the caller isn't an approved follower of: only the name shows.</param>
/// <param name="Activity">Their recent activity; empty when the caller can't see it.</param>
/// <param name="Shares">Whether the caller can see their activity.</param>
/// <param name="Lists">The lists they share.</param>
public record PersonPageDto(PersonDto Person, bool Shares, IReadOnlyList<FeedItemDto> Activity, bool CanSee = true,
    IReadOnlyList<SharedListSummaryDto>? Lists = null);

/// <param name="Following">The follow is in place (approved).</param>
/// <param name="Requested">It's a request to a private profile, waiting for approval.</param>
public record FollowStateDto(bool Following, bool Requested);

public record FeedDto(IReadOnlyList<FeedItemDto> Items, DateTime? NextBefore);

/// <param name="Kind">"watched", "finished", "followed" or "rated".</param>
/// <param name="Episodes">For "watched": how many episodes.</param>
/// <param name="First">For "watched": the earliest of them; null when the catalog copy doesn't know it yet.</param>
/// <param name="Last">For "watched": the latest of them, when more than one.</param>
public record FeedItemDto(Guid Id, string UserId, string DisplayName, string Kind, Guid ShowId, string? ShowTitle, string? PosterUrl,
    int Episodes, EpisodeCodeDto? First, EpisodeCodeDto? Last, int? Stars, DateTime OccurredAtUtc, string? Avatar = null);

/// <summary>
/// Numbers only: a follower may not have seen the episode, so titles stay out of the feed.
/// </summary>
public record EpisodeCodeDto(int SeasonNumber, int EpisodeNumber);

public record SharedListSummaryDto(Guid ListId, string Name, string? Description, int Shows, DateTime UpdatedAtUtc);

public record SharedListDto(Guid ListId, PersonDto Owner, string Name, string? Description, IReadOnlyList<ListShowDto> Shows, DateTime UpdatedAtUtc);

public record ListShowDto(Guid ShowId, string? Title, string? PosterUrl);
