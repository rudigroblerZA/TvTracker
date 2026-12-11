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
        var e = new GroupPickDecidedIntegrationEvent("ann", Guid.NewGuid(), group, "Sunday crew", Guid.NewGuid(), "Severance", VotedNo: false);

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var handling = Context();
            await new GroupPickNotificationHandler(handling).HandleAsync(e, Ct);
        }

        await using var db = Context();
        var item = Assert.Single(await db.Inbox.ToListAsync(Ct));
        Assert.Equal(("ann", NotificationKind.GroupPick, "Sunday crew picked Severance", $"/groups/{group}"), (item.UserId, item.Kind, item.Title, item.Link));
        Assert.Contains("We've put it on your list if it wasn't there already.", item.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "You voted no, so we haven't added it to your list")]
    // From before picks were put on lists: nothing is added, and nothing says it was.
    [InlineData(null, "Open the group to see how the vote went and add it to your list.")]
    public async Task A_member_whose_list_the_pick_is_not_put_on_is_not_told_it_was(bool? votedNo, string says)
    {
        await using (var handling = Context())
        {
            await new GroupPickNotificationHandler(handling).HandleAsync(
                new GroupPickDecidedIntegrationEvent("bob", Guid.NewGuid(), Guid.NewGuid(), "Sunday crew", Guid.NewGuid(), "Severance", votedNo), Ct);
        }

        await using var db = Context();
        var body = Assert.Single(await db.Inbox.ToListAsync(Ct)).Body;
        Assert.Contains(says, body, StringComparison.Ordinal);
        Assert.DoesNotContain("We've put it on your list", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GroupNewsIntegrationEvent.Added, "Ann added you to Sunday crew")]
    [InlineData(GroupNewsIntegrationEvent.RoundOpened, "Sunday crew is picking a show")]
    public async Task News_of_a_group_is_one_inbox_item_linking_to_it(string kind, string title)
    {
        var group = Guid.NewGuid();
        var e = new GroupNewsIntegrationEvent("bob", group, "Sunday crew", kind, "Ann");

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var handling = Context();
            await new GroupNewsNotificationHandler(handling).HandleAsync(e, Ct);
        }

        await using var db = Context();
        var item = Assert.Single(await db.Inbox.ToListAsync(Ct));
        Assert.Equal(("bob", title, $"/groups/{group}"), (item.UserId, item.Title, item.Link));
    }

    [Fact]
    public async Task News_of_a_kind_this_build_does_not_know_is_left_out()
    {
        await using (var handling = Context())
        {
            await new GroupNewsNotificationHandler(handling).HandleAsync(new GroupNewsIntegrationEvent("bob", Guid.NewGuid(), "Sunday crew", "renamed", "Ann"), Ct);
        }

        await using var db = Context();
        Assert.Empty(await db.Inbox.ToListAsync(Ct));
    }
}
