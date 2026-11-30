using System.Reflection;
using System.Text.RegularExpressions;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;

namespace Privacy.IntegrationTests;

/// <summary>
/// An event that names one member says so (<see cref="IAboutMember"/>), which is what lets the inbox skip it once that
/// member's deletion is on record. Nothing makes a new event say it, so this looks at every event type: one with a
/// member's id among its properties implements the interface, or is listed here with why not.
/// </summary>
public sealed partial class MemberEventTests
{
    [GeneratedRegex("(UserId|FollowerId|FolloweeId|BlockerId|BlockedId|ById|ModeratorId)$")]
    private static partial Regex MemberProperty();

    /// <summary>
    /// Events that name a member and must still be applied after their deletion is on record.
    /// </summary>
    private static readonly Dictionary<Type, string> Exempt = new()
    {
        [typeof(UserDeletedIntegrationEvent)] = "It is the deletion itself: every service has to apply it."
    };

    [Fact]
    public void Every_event_that_names_a_member_is_marked_as_about_them()
    {
        var events = typeof(UserDeletedIntegrationEvent).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IntegrationEvent).IsAssignableFrom(t))
            .ToList();
        Assert.True(events.Count > 20, "The events weren't found; has the assembly moved?");

        var unmarked = events
            .Where(t => !typeof(IAboutMember).IsAssignableFrom(t) && !Exempt.ContainsKey(t))
            .Where(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(p => p.PropertyType == typeof(string) && MemberProperty().IsMatch(p.Name)))
            .Select(t => t.Name)
            .Order()
            .ToList();

        Assert.True(unmarked.Count == 0, "These events name a member and don't implement IAboutMember, so one that arrives after the member "
            + "was deleted is still applied: " + string.Join(", ", unmarked));
    }
}
