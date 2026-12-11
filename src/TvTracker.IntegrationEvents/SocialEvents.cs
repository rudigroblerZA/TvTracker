using TvTracker.EventBus;

namespace TvTracker.IntegrationEvents;

/// <summary>
/// A group's pick round closed with a winner: one of these for each member, so each can be told. The show is
/// suggested to them, not added to what they follow.
/// </summary>
public record GroupPickDecidedIntegrationEvent(string UserId, Guid RoundId, Guid GroupId, string GroupName, Guid ShowId, string ShowTitle)
    : IntegrationEvent, IAboutMember;
