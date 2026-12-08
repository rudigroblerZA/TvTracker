using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Discover: the lists made across shows, one at a time, chosen by tab and narrowed by genre, with the choice held
/// in the address.
/// </summary>
public class DiscoverTests : PageTests
{
    private static readonly Guid Severance = Guid.NewGuid(), Finale = Guid.NewGuid();

    private static readonly string[] Genres = ["Comedy", "Drama"];

    private const string Lists = "analytics/api/v1/insights/discover";

    private static DiscoveryItem Show(double value, double? rated = 8.7) => new(Severance, "Severance", null, rated, value, null, null, null, null);

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The page at <paramref name="address"/>, opened by a member once its list is in.
    /// </summary>
    private IRenderedComponent<Discover> Open(string address = "discover")
    {
        SignIn();
        Address.NavigateTo(address);
        var cut = Render<Discover>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static string[] Tabs(IRenderedComponent<Discover> cut) => [.. cut.FindAll("[role=tab]").Select(t => t.TextContent)];

    [Fact]
    public void Signed_out_it_asks_to_sign_in_and_asks_for_no_list()
    {
        var cut = Render<Discover>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to discover hidden gems", cut.Markup));
        Assert.Empty(cut.FindAll("[role=tab]"));
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith($"GET {Lists}", StringComparison.Ordinal));
    }

    [Fact]
    public void Signing_in_while_the_page_is_open_brings_the_list()
    {
        Service.Get($"{Lists}/hidden-gems", new[] { Show(8.7) });
        var cut = Render<Discover>();
        cut.WaitForAssertion(() => Assert.Contains("Sign in to discover hidden gems", cut.Markup));

        SignIn();

        cut.WaitForElement("ol.discovery a");
        Assert.Single(Service.Queries($"{Lists}/hidden-gems"));
    }

    [Fact]
    public void A_member_gets_the_first_list_thirty_long_with_each_show_linked()
    {
        Service.Get($"{Lists}/hidden-gems", new[] { Show(8.7) });

        var cut = Open();

        Assert.Equal("Hidden gems", cut.Find("[role=tab][aria-selected=true]").TextContent);
        Assert.Equal($"shows/{Severance}", cut.Find("ol.discovery a").GetAttribute("href"));
        Assert.Contains("Show rated", cut.Find("ol.discovery .muted").TextContent);
        Assert.Equal("limit=30", Assert.Single(Service.Queries($"{Lists}/hidden-gems")));
    }

    [Fact]
    public void The_tabs_say_which_list_is_selected()
    {
        Service.Get($"{Lists}/bingeable", Array.Empty<DiscoveryItem>());

        var cut = Open("discover?list=bingeable");

        // "true" on the one chosen and "false" on each of the rest, as a screen reader is told it.
        var tabs = cut.FindAll("[role=tab]");
        Assert.Equal(["Bingeable"], tabs.Where(t => t.GetAttribute("aria-selected") == "true").Select(t => t.TextContent));
        Assert.All(tabs.Where(t => t.TextContent != "Bingeable"), t => Assert.Equal("false", t.GetAttribute("aria-selected")));
    }

    [Fact]
    public void A_list_behind_a_flag_has_a_tab_only_while_the_flag_is_on()
    {
        FlagsOn.Add(FeatureFlags.GetsGood);

        var tabs = Tabs(Open());

        Assert.Contains("Worth the wait", tabs);
        Assert.DoesNotContain("Worth your time", tabs);
        Assert.DoesNotContain("Great endings", tabs);
        Assert.Equal(8, tabs.Length);
    }

    [Fact]
    public void The_address_chooses_the_list_and_the_genre()
    {
        Service.Get("catalog/api/v1/genres", Genres);
        Service.Get($"{Lists}/bingeable", new[] { Show(540) });

        var cut = Open("discover?list=bingeable&genre=Drama");

        Assert.Equal("Bingeable", cut.Find("[role=tab][aria-selected=true]").TextContent);
        Assert.Contains("9 h to watch it all", cut.Find("ol.discovery .muted").TextContent);
        Assert.Equal("limit=30&genre=Drama", Assert.Single(Service.Queries($"{Lists}/bingeable")));
        Assert.Equal(["All genres", "Comedy", "Drama"], cut.FindAll("select option").Select(o => o.TextContent));
    }

    [Fact]
    public void A_list_the_address_names_whose_flag_is_off_falls_back_to_the_first()
    {
        var cut = Open("discover?list=great-endings");

        Assert.Equal("Hidden gems", cut.Find("[role=tab][aria-selected=true]").TextContent);
        Assert.DoesNotContain(Service.Calls, c => c == $"GET {Lists}/great-endings");
    }

    [Fact]
    public void Choosing_a_tab_or_a_genre_goes_to_its_address_and_the_first_list_and_all_genres_have_none()
    {
        Service.Get("catalog/api/v1/genres", Genres);
        var cut = Open();

        cut.FindAll("[role=tab]").Single(t => t.TextContent == "Best finales").Click();
        Assert.EndsWith("/discover?list=best-finales", Address.Uri, StringComparison.Ordinal);

        cut.Find("select").Change("Comedy");
        Assert.EndsWith("/discover?list=best-finales&genre=Comedy", Address.Uri, StringComparison.Ordinal);

        cut.FindAll("[role=tab]").Single(t => t.TextContent == "Hidden gems").Click();
        Assert.EndsWith("/discover?genre=Comedy", Address.Uri, StringComparison.Ordinal);

        cut.Find("select").Change("");
        Assert.EndsWith("/discover", Address.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_of_episodes_links_each_to_its_episode()
    {
        Service.Get($"{Lists}/best-finales", new[] { new DiscoveryItem(Severance, "Severance", null, 8.7, 9.6, Finale, 1, 9, "The We We Are") });

        var cut = Open("discover?list=best-finales");

        var episode = cut.FindAll("ol.discovery a").Single(a => a.GetAttribute("href") == $"episodes/{Finale}");
        Assert.Equal("The We We Are", episode.TextContent);
        Assert.Equal("S01E09", cut.Find("ol.discovery .code").TextContent);
        Assert.Contains("Finale rated", cut.Find("ol.discovery .muted").TextContent);
    }

    [Fact]
    public void An_empty_list_says_so_and_names_the_genre()
    {
        Service.Get($"{Lists}/hidden-gems", Array.Empty<DiscoveryItem>());

        var cut = Open("discover?genre=Western");

        Assert.Contains("Nothing here yet for Western.", cut.Markup);
    }

    [Fact]
    public void A_list_that_cant_be_read_is_said_and_genres_that_cant_be_are_left_out()
    {
        Service.Fails(HttpMethod.Get, "catalog/api/v1/genres");
        Service.Fails(HttpMethod.Get, $"{Lists}/hidden-gems");

        var cut = Open();

        cut.WaitForElement("[role=alert]");
        Assert.Equal(["All genres"], cut.FindAll("select option").Select(o => o.TextContent));
        Assert.Empty(cut.FindAll("ol.discovery"));
    }
}
