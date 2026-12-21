using Microsoft.EntityFrameworkCore;
using Social.API.Notifications;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// Events don't always arrive in the order they were sent. What alerts keep of a member's profile goes by when an
/// event was sent, so one that arrives late doesn't undo something newer. (Who follows a show is Social's own copy,
/// whose cases are in Social's tests.)
/// </summary>
public sealed class LateEventTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    [Fact]
    public async Task The_time_zone_sent_last_is_kept()
    {
        var user = $"user-{Guid.NewGuid():N}";
        UserProfileUpdatedIntegrationEvent[] inOrderOfArrival =
        [
            new UserProfileUpdatedIntegrationEvent(user, "A", null, "Africa/Johannesburg", "ZA", "en") { CreatedAt = Now.AddMinutes(2) },
            new UserProfileUpdatedIntegrationEvent(user, "A", null, "Europe/London", "GB", "en") { CreatedAt = Now.AddMinutes(1) }
        ];

        foreach (var e in inOrderOfArrival)
        {
            await using var handling = Context();
            await new NotificationProfileHandlers(handling, Time).HandleAsync(e, Ct);
        }

        await using var db = Context();
        Assert.Equal("Africa/Johannesburg", (await db.NotificationPreferences.AsNoTracking().SingleAsync(p => p.UserId == user, Ct)).TimeZone);
    }
}
