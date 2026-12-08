using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The Shows view of My shows: the shows a member follows with how far along each is, narrowed to one status by
/// its tab.
/// </summary>
public class FollowedShowsViewTests : PageTests
{
    private const string Path = "tracking/api/v1/follows";

    private static readonly Guid Severance = Guid.NewGuid(), Lost = Guid.NewGuid();

    private static Follow Following(Guid show, string? title, WatchStatus status, int watched, int aired) => new(show, title, null, ShowStatus.Airing, status, watched, aired, DateTime.UtcNow);

    private static readonly Follow[] Both = [Following(Severance, "Severance", WatchStatus.Watching, 3, 10), Following(Lost, "Lost", WatchStatus.Completed, 121, 121)];

    private IRenderedComponent<FollowedShowsView> Open()
    {
        SignIn();
        var cut = Render<FollowedShowsView>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private static string[] Selected(IRenderedComponent<FollowedShowsView> cut) =>
        [.. cut.FindAll("[role=tab]").Where(t => t.GetAttribute("aria-selected") == "true").Select(t => t.TextContent)];

    [Fact]
    public void A_member_who_follows_nothing_is_told_there_are_no_shows_here_yet()
    {
        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("No shows here yet.", cut.Markup));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.Empty(cut.FindAll(".card-grid"));
    }

    [Fact]
    public void Every_show_followed_is_a_card_with_its_status_and_how_far_along_it_is()
    {
        Service.Get(Path, Both);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Severance", "Lost"], Texts(cut, ".show-card-title")));
        Assert.Equal(["Watching", "3 / 10", "Completed", "121 / 121"], Texts(cut, ".show-card-body .muted.small"));
        Assert.Equal([("10", "3"), ("121", "121")], cut.FindAll("progress").Select(p => (p.GetAttribute("max")!, p.GetAttribute("value")!)));
        Assert.Equal([$"shows/{Severance}", $"shows/{Lost}"], cut.FindAll("a.show-card").Select(a => a.GetAttribute("href")));
        Assert.Equal([""], Service.Queries(Path));
    }

    [Fact]
    public void A_show_with_nothing_aired_has_no_progress_and_one_not_named_yet_says_it_is_on_its_way()
    {
        Service.Get(Path, new[] { Following(Severance, null, WatchStatus.PlanToWatch, 0, 0) });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Loading show…"], Texts(cut, ".show-card-title")));
        Assert.Equal(["Plan to watch"], Texts(cut, ".show-card-body .muted.small"));
        Assert.Empty(cut.FindAll("progress"));
    }

    [Fact]
    public void There_is_a_tab_for_all_and_for_each_status_with_all_chosen_to_start_with()
    {
        var cut = Open();

        Assert.Equal(["All", "Watching", "Plan to watch", "Completed", "Paused", "Stopped"], Texts(cut, "[role=tab]"));
        Assert.Equal(["All"], Selected(cut));
        Assert.Equal(5, cut.FindAll("[role=tab][aria-selected=false]").Count);
    }

    [Fact]
    public void A_status_tab_asks_for_the_shows_of_that_status_and_all_brings_the_rest_back()
    {
        Service.Get(Path, Both);
        Service.Get($"{Path}?status=Completed", Both[1..]);
        var cut = Open();
        cut.WaitForElement(".card-grid");

        cut.FindAll("[role=tab]")[3].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Lost"], Texts(cut, ".show-card-title")));
        Assert.Equal(["", "status=Completed"], Service.Queries(Path));
        Assert.Equal(["Completed"], Selected(cut));

        cut.FindAll("[role=tab]")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Severance", "Lost"], Texts(cut, ".show-card-title")));
        Assert.Equal(["All"], Selected(cut));
    }

    [Fact]
    public void A_status_with_no_shows_says_so()
    {
        Service.Get(Path, Both);
        Service.Get($"{Path}?status=Paused", Array.Empty<Follow>());
        var cut = Open();
        cut.WaitForElement(".card-grid");

        cut.FindAll("[role=tab]")[4].Click();

        cut.WaitForAssertion(() => Assert.Contains("No shows here yet.", cut.Markup));
        Assert.Empty(cut.FindAll(".card-grid"));
    }

    [Fact]
    public void Shows_that_cant_be_read_say_so_instead_of_loading_for_ever_and_trying_again_shows_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Service.Get(Path, Both);

        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Severance", "Lost"], Texts(cut, ".show-card-title")));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_status_that_cant_be_read_doesnt_leave_the_other_shows_under_its_tab()
    {
        Service.Get(Path, Both);
        var cut = Open();
        cut.WaitForElement(".card-grid");
        Service.Fails(HttpMethod.Get, $"{Path}?status=Completed");

        cut.FindAll("[role=tab]")[3].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Equal(["Completed"], Selected(cut));
        Assert.Empty(cut.FindAll(".show-card"));
        Assert.DoesNotContain("Loading…", cut.Markup);

        // Trying again asks for the status chosen.
        Service.Get($"{Path}?status=Completed", Both[1..]);
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Lost"], Texts(cut, ".show-card-title")));
        Assert.Equal("status=Completed", Service.Queries(Path)[^1]);
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void The_members_lists_are_a_link_away()
    {
        var cut = Open();

        var lists = cut.Find(".tool-links a");
        Assert.Equal("lists", lists.GetAttribute("href"));
        Assert.Contains("Your own lists of shows, to keep or share.", Text(lists));
    }
}
