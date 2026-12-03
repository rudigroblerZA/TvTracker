namespace TvTracker.EventBus;

/// <summary>
/// An event about one member: something they did, or something of theirs. A service that has recorded the member's
/// deletion doesn't apply such an event afterwards (the inbox skips it), so one delivered late can't bring back what
/// the deletion removed. A new event with a member's id implements this; the event that says a member was deleted
/// doesn't.
/// </summary>
public interface IAboutMember
{
    string UserId { get; }
}
