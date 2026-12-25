using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The Inbox view of My shows: a member's notifications, how many are unread, each opened where it leads and
/// marked read on the way, and all of them marked read at once.
/// </summary>
public class InboxViewTests : PageTests
{
    private const string InboxPath = "notifications/api/v1/inbox";
    private const string ReadAllPath = "notifications/api/v1/inbox/read-all";
    private const string Failed = "Something went wrong on our side. Please try again.";

    private static readonly Guid Severance = Guid.Parse("50000000-0000-0000-0000-000000000001");

    private static readonly InboxItem NewEpisode = new(IdOf(1), NotificationKind.NewEpisode, "Severance", "S02E05 airs tonight", $"/episodes/{IdOf(9)}",
        Severance, IdOf(9), DateTime.UtcNow.AddMinutes(-5.5), IsRead: false);

    private static readonly InboxItem Renewed = new(IdOf(2), NotificationKind.StatusChange, "Slow Horses", "Renewed for a sixth season", null,
        Guid.Parse("50000000-0000-0000-0000-000000000002"), null, DateTime.UtcNow.AddHours(-3.5), IsRead: true);

    /// <summary>
    /// The unread counts the view told the page of, in order.
    /// </summary>
    private readonly List<int> unread = [];

    private static Guid IdOf(int n) => Guid.Parse($"10000000-0000-0000-0000-{n:000000000000}");

    private static string ReadPath(InboxItem item) => $"notifications/api/v1/inbox/{item.Id}/read";

    private IRenderedComponent<InboxView> Show() => Render<InboxView>(p => p.Add(x => x.UnreadChanged, unread.Add));

    /// <summary>
    /// The inbox with <paramref name="items"/> in it, once they are listed.
    /// </summary>
    private IRenderedComponent<InboxView> Open(params InboxItem[] items)
    {
        Service.Get(InboxPath, new InboxPage(items, items.Count(i => !i.IsRead)));
        var cut = Show();
        cut.WaitForElement(".actions");
        return cut;
    }

    private static IElement Button(IRenderedComponent<InboxView> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    private string WentTo => Services.GetRequiredService<NavigationManager>().ToBaseRelativePath(Services.GetRequiredService<NavigationManager>().Uri);

    [Fact]
    public void Notifications_are_listed_with_what_each_is_about_and_how_long_ago()
    {
        var cut = Open(NewEpisode, Renewed);

        Assert.Equal(["Severance S02E05 airs tonight 5 min ago", "Slow Horses Renewed for a sixth season 3 h ago"], Texts(cut, "ul.inbox li"));
        Assert.Equal(["unread", ""], cut.FindAll("ul.inbox li").Select(li => li.ClassName ?? ""));
        Assert.Equal(["unreadOnly=false"], Service.Queries(InboxPath));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void It_says_how_many_are_unread_tells_the_page_and_offers_to_mark_them_all_read()
    {
        var cut = Open(NewEpisode, Renewed);

        Assert.Equal("1 unread", Text(cut.Find(".actions span")));
        Assert.Equal([1], unread);
        Assert.Contains("Mark all as read", Texts(cut, "button"));
    }

    [Fact]
    public void With_nothing_unread_there_is_nothing_to_mark()
    {
        var cut = Open(Renewed);

        Assert.Equal("0 unread", Text(cut.Find(".actions span")));
        Assert.Equal([0], unread);
        Assert.DoesNotContain("Mark all as read", Texts(cut, "button"));
    }

    [Fact]
    public void An_empty_inbox_says_what_will_arrive_in_it()
    {
        var cut = Open();

        Assert.Equal("No notifications yet. You'll hear here when new episodes of your shows air.", Text(cut.Find("p.muted")));
        Assert.Empty(cut.FindAll("ul.inbox"));
    }

    [Fact]
    public void It_links_to_the_notification_settings()
    {
        var cut = Open();

        var link = cut.Find(".actions a");
        Assert.Equal(("Notification settings", "settings#notifications"), (Text(link), link.GetAttribute("href")));
    }

    [Fact]
    public void Opening_an_unread_notification_marks_it_read_and_goes_where_it_leads()
    {
        var cut = Open(NewEpisode, Renewed);

        cut.FindAll("ul.inbox button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal($"episodes/{IdOf(9)}", WentTo));
        Assert.Contains($"POST {ReadPath(NewEpisode)}", Service.Calls);
    }

    [Fact]
    public void Opening_one_already_read_goes_there_without_marking_it_again()
    {
        var cut = Open(NewEpisode, Renewed);

        cut.FindAll("ul.inbox button")[1].Click();

        // One that leads nowhere of its own leads to its show.
        cut.WaitForAssertion(() => Assert.Equal($"shows/{Renewed.ShowId}", WentTo));
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public void A_notification_that_can_not_be_marked_read_is_opened_all_the_same()
    {
        Service.Fails(HttpMethod.Post, ReadPath(NewEpisode));
        var cut = Open(NewEpisode);

        cut.FindAll("ul.inbox button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal($"episodes/{IdOf(9)}", WentTo));
    }

    [Fact]
    public void Mark_all_as_read_sends_it_and_reads_the_inbox_again()
    {
        Service.On(HttpMethod.Post, ReadAllPath, _ =>
        {
            Service.Get(InboxPath, new InboxPage([NewEpisode with { IsRead = true }, Renewed], 0));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = Open(NewEpisode, Renewed);

        Button(cut, "Mark all as read").Click();

        cut.WaitForAssertion(() => Assert.Equal("0 unread", Text(cut.Find(".actions span"))));
        Assert.Contains($"POST {ReadAllPath}", Service.Calls);
        Assert.Empty(cut.FindAll("ul.inbox li.unread"));
        Assert.DoesNotContain("Mark all as read", Texts(cut, "button"));
        // The page hears of the new count too.
        Assert.Equal([1, 0], unread);
    }

    [Fact]
    public void Marking_all_read_that_fails_says_so_and_leaves_the_inbox_as_it_was()
    {
        Service.Fails(HttpMethod.Post, ReadAllPath);
        var cut = Open(NewEpisode, Renewed);

        Button(cut, "Mark all as read").Click();

        cut.WaitForAssertion(() => Assert.Equal([Failed], Alerts(cut)));
        Assert.Equal("1 unread", Text(cut.Find(".actions span")));
        Assert.Single(cut.FindAll("ul.inbox li.unread"));

        // Made again once the service takes it, and the notice goes.
        Service.On(HttpMethod.Post, ReadAllPath, _ =>
        {
            Service.Get(InboxPath, new InboxPage([NewEpisode with { IsRead = true }, Renewed], 0));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        Button(cut, "Mark all as read").Click();

        cut.WaitForAssertion(() => Assert.Equal("0 unread", Text(cut.Find(".actions span"))));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void An_inbox_that_can_not_be_read_says_so_without_staying_as_loading()
    {
        Service.Fails(HttpMethod.Get, InboxPath);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal([Failed], Alerts(cut)));
        Assert.DoesNotContain("Loading…", Texts(cut, "p"));
        Assert.Empty(cut.FindAll(".actions"));
        Assert.Empty(unread);
    }

    [Fact]
    public void An_inbox_that_could_not_be_read_is_read_when_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, InboxPath);
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Single(Alerts(cut)));
        Service.Get(InboxPath, new InboxPage([NewEpisode], 1));

        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("ul.inbox li")));
        Assert.Empty(Alerts(cut));
        Assert.Equal([1], unread);
    }

    [Fact]
    public void A_service_with_no_inbox_for_the_member_shows_an_empty_one()
    {
        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal("No notifications yet. You'll hear here when new episodes of your shows air.", Text(cut.Find("p.muted"))));
        Assert.Equal("0 unread", Text(cut.Find(".actions span")));
        Assert.Equal([0], unread);
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection, or try again in a moment."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", Texts(cut, "p"));
    }

    [Fact]
    public void A_session_that_has_ended_says_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Get, InboxPath, HttpStatusCode.Unauthorized);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(["Your session has ended. Please sign in again."], Alerts(cut)));
    }
}
