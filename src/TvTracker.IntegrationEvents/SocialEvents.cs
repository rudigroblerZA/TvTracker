using TvTracker.EventBus;

namespace TvTracker.IntegrationEvents;

/// <summary>
/// A group's pick round closed with a winner: one of these for each member. Notifications tells them, and Catalog
/// puts the show on their list as one they plan to watch.
/// </summary>
/// <param name="VotedNo">The member voted no on the pick: they are told of it, and it is not put on their list.</param>
public record GroupPickDecidedIntegrationEvent(string UserId, Guid RoundId, Guid GroupId, string GroupName, Guid ShowId, string ShowTitle, bool VotedNo = false)
    : IntegrationEvent, IAboutMember;
