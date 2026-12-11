using TvTracker.EventBus;

namespace TvTracker.IntegrationEvents;

/// <summary>
/// A group's pick round closed with a winner: one of these for each member. Notifications tells them, and Catalog
/// puts the show on their list as one they plan to watch.
/// </summary>
/// <param name="VotedNo">Whether the member voted no on the pick: they are told of it either way, and it is put on
/// their list only when this says they did not. Null in an event from before picks were put on lists, which adds
/// nothing.</param>
public record GroupPickDecidedIntegrationEvent(string UserId, Guid RoundId, Guid GroupId, string GroupName, Guid ShowId, string ShowTitle, bool? VotedNo = null)
    : IntegrationEvent, IAboutMember;
