using Microsoft.EntityFrameworkCore;
using Notifications.API.IntegrationEvents;
using Notifications.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// A group's pick reaches each member's inbox once, linking to the group.
/// </summary>
public class GroupPickNotificationTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    [Fact]
    public async Task A_groups_pick_is_one_inbox_item_for_the_member_however_often_it_is_delivered()
    {
        var group = Guid.NewGuid();
        var e = new GroupPickDecidedIntegrationEvent("ann", Guid.NewGuid(), group, "Sunday crew", Guid.NewGuid(), "Severance");

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var handling = Context();
            await new GroupPickNotificationHandler(handling).HandleAsync(e, Ct);
        }

        await using var db = Context();
        var item = Assert.Single(await db.Inbox.ToListAsync(Ct));
        Assert.Equal(("ann", NotificationKind.GroupPick, "Sunday crew picked Severance", $"/groups/{group}"), (item.UserId, item.Kind, item.Title, item.Link));
    }
}
