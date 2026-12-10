using TvTracker.EventBus;

namespace TvTracker.IntegrationEvents;

// Published by Catalog.API

public record ShowRatedIntegrationEvent(string UserId, Guid ShowId, int Stars) : IntegrationEvent, IAboutMember;

public record EpisodeRatedIntegrationEvent(string UserId, Guid ShowId, Guid EpisodeId, int Stars) : IntegrationEvent, IAboutMember;

/// <summary>
/// The user removed their rating of a show.
/// </summary>
public record ShowRatingRemovedIntegrationEvent(string UserId, Guid ShowId) : IntegrationEvent, IAboutMember;

/// <summary>
/// The user removed their rating of an episode.
/// </summary>
public record EpisodeRatingRemovedIntegrationEvent(string UserId, Guid ShowId, Guid EpisodeId) : IntegrationEvent, IAboutMember;

/// <summary>
/// One user's show and episode ratings as Ratings has them, sent after start and daily, so consumers can repair copies
/// that missed events (see <see cref="TrackingSnapshotIntegrationEvent"/>).
/// </summary>
/// <param name="TakenAtUtc">When the snapshot was read. A consumer keeps ratings it changed after this.</param>
public record RatingsSnapshotIntegrationEvent(string UserId, DateTimeOffset TakenAtUtc, IReadOnlyList<SnapshotShowRating> Shows,
    IReadOnlyList<SnapshotEpisodeRating> Episodes) : IntegrationEvent, IAboutMember;

public record SnapshotShowRating(Guid ShowId, int Stars, DateTimeOffset RatedAtUtc);

public record SnapshotEpisodeRating(Guid ShowId, Guid EpisodeId, int Stars, DateTimeOffset RatedAtUtc);
