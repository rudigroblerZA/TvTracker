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

/// <summary>
/// Something happened in a group that a member wasn't there for: one of these for each member to tell.
/// </summary>
/// <param name="Kind"><see cref="Added"/> or <see cref="RoundOpened"/>.</param>
/// <param name="ByName">Who did it, as their profile names them.</param>
public record GroupNewsIntegrationEvent(string UserId, Guid GroupId, string GroupName, string Kind, string ByName) : IntegrationEvent, IAboutMember
{
    /// <summary>
    /// A friend put the member in the group.
    /// </summary>
    public const string Added = "added";

    /// <summary>
    /// Someone started a round of picking a show.
    /// </summary>
    public const string RoundOpened = "round-opened";
}

/// <summary>
/// Something happened in a Plot twist league that a member should hear of: one of these for each member to tell.
/// Nothing in it says how the episode went, or what anyone guessed: no question, answer, score or episode title.
/// </summary>
/// <param name="Kind"><see cref="Opened"/>, <see cref="LocksSoon"/> or <see cref="Results"/>.</param>
/// <param name="ByName">Who opened the league, as their profile names them; only with <see cref="Opened"/>.</param>
public record PlotTwistNewsIntegrationEvent(string UserId, Guid LeagueId, string GroupName, string ShowTitle, string Kind, string? ByName = null)
    : IntegrationEvent, IAboutMember
{
    /// <summary>
    /// Someone in the member's group opened a league.
    /// </summary>
    public const string Opened = "opened";

    /// <summary>
    /// The league locks within a day, and the member hasn't answered everything.
    /// </summary>
    public const string LocksSoon = "locks-soon";

    /// <summary>
    /// Every answer is final: the member, a player, has a score to see once they have watched.
    /// </summary>
    public const string Results = "results";
}
