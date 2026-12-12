using Microsoft.EntityFrameworkCore;
using Notifications.API.IntegrationEvents;
using Notifications.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// News of a Plot twist league reaches a member's inbox once, links to the league and says nothing of the story.
/// </summary>
public class PlotTwistNotificationTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    [Theory]
    [InlineData(PlotTwistNewsIntegrationEvent.Opened, NotificationKind.PlotTwistOpened, "Ann started a Plot twist league for Severance", "Sunday crew is betting on what happens.")]
    [InlineData(PlotTwistNewsIntegrationEvent.LocksSoon, NotificationKind.PlotTwistLocksSoon, "The Severance league locks within a day", "You haven't answered every question in Sunday crew's league.")]
    [InlineData(PlotTwistNewsIntegrationEvent.Results, NotificationKind.PlotTwistResults, "Plot twist results are in for Severance", "Once you've watched the episode")]
    public async Task League_news_is_one_inbox_item_linking_to_the_league(string kind, NotificationKind expected, string title, string says)
    {
        var league = Guid.NewGuid();
        var e = new PlotTwistNewsIntegrationEvent("bob", league, "Sunday crew", "Severance", kind, kind == PlotTwistNewsIntegrationEvent.Opened ? "Ann" : null);

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var handling = Context();
            await new PlotTwistNotificationHandler(handling).HandleAsync(e, Ct);
        }

        await using var db = Context();
        var item = Assert.Single(await db.Inbox.ToListAsync(Ct));
        Assert.Equal(("bob", expected, title, $"/leagues/{league}"), (item.UserId, item.Kind, item.Title, item.Link));
        Assert.Contains(says, item.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task News_of_a_kind_this_build_does_not_know_is_left_out()
    {
        await using (var handling = Context())
        {
            await new PlotTwistNotificationHandler(handling).HandleAsync(new PlotTwistNewsIntegrationEvent("bob", Guid.NewGuid(), "Sunday crew", "Severance", "rematch"), Ct);
        }

        await using var db = Context();
        Assert.Empty(await db.Inbox.ToListAsync(Ct));
    }
}
