using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Layout;

namespace UI.UnitTests.Pages;

/// <summary>
/// The Android app's floating bar of main sections: only where the host asks for it, in place of the header's
/// links, with the section being looked at marked.
/// </summary>
public class BottomBarTests : PageTests
{
    private IRenderedComponent<MainLayout> Layout() => Render<MainLayout>(p => p.Add(l => l.Body, b => b.AddMarkupContent(0, "<p>A page</p>")));

    private static string[] Sections(IRenderedComponent<MainLayout> cut, string nav) => [.. cut.FindAll($"{nav} a").Select(a => a.TextContent.Trim())];

    [Fact]
    public void Where_the_host_doesnt_ask_for_it_the_sections_stay_in_the_header()
    {
        SignIn();

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Contains("Up Next", Sections(cut, ".app-header .nav")));
        Assert.Empty(cut.FindAll(".bottom-bar"));
        Assert.DoesNotContain("has-bottom-bar", cut.Find(".app").ClassName);
    }

    [Fact]
    public void On_android_a_member_has_five_sections_in_the_bar_and_none_in_the_header()
    {
        Device.BottomBar = true;
        SignIn();

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Equal(["Up Next", "My shows", "Discover", "Insights", "Search"], Sections(cut, ".bottom-bar")));
        Assert.Empty(cut.FindAll(".app-header .nav"));
        Assert.Contains("has-bottom-bar", cut.Find(".app").ClassName);
        // The name in the header still goes home, and the account menu is where it was.
        Assert.Equal("", cut.Find(".app-header a.brand").GetAttribute("href"));
    }

    [Fact]
    public void Signed_out_the_bar_has_the_sections_anyone_can_open()
    {
        Device.BottomBar = true;

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Equal(["Home", "Discover", "Search"], Sections(cut, ".bottom-bar")));
    }

    [Fact]
    public void The_section_being_looked_at_is_marked_and_a_page_under_it_keeps_the_mark()
    {
        Device.BottomBar = true;
        SignIn();
        var navigation = Services.GetRequiredService<NavigationManager>();
        var cut = Layout();
        cut.WaitForElement(".bottom-bar a");

        navigation.NavigateTo("discover/hidden-gems");

        cut.WaitForAssertion(() => Assert.Equal("Discover", Assert.Single(cut.FindAll(".bottom-bar a.active")).TextContent.Trim()));

        // My shows is the list itself: a show's page, under the same path, isn't it.
        navigation.NavigateTo("shows/0b0e5a2e-0000-4000-8000-000000000001");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".bottom-bar a.active")));
    }

    [Fact]
    public void On_the_web_a_member_has_both_the_header_links_and_the_bar_for_the_width_to_pick_from()
    {
        Device.BottomBarWhenNarrow = true;
        SignIn();

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Equal(["Up Next", "My shows", "Discover", "Insights", "Search"], Sections(cut, ".bottom-bar")));
        Assert.Contains("Up Next", Sections(cut, ".app-header .nav"));
        Assert.Contains("narrow-bottom-bar", cut.Find(".app").ClassName);
        Assert.DoesNotContain("has-bottom-bar", cut.Find(".app").ClassName);
    }

    [Fact]
    public void On_the_web_a_visitor_keeps_the_header_links_alone()
    {
        Device.BottomBarWhenNarrow = true;

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Contains("Discover", Sections(cut, ".app-header .nav")));
        Assert.Empty(cut.FindAll(".bottom-bar"));
    }

    [Fact]
    public void On_a_tv_the_sections_are_in_the_header_and_the_remote_is_listened_for()
    {
        Device.Tv = true;
        SignIn();

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Contains("Up Next", Sections(cut, ".app-header .nav")));
        Assert.Empty(cut.FindAll(".bottom-bar"));
        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, i => i.Identifier == "import" && (string?)i.Arguments[0] == "./_content/TvTracker.UI/tv.js"));
    }

    [Fact]
    public void Off_a_tv_the_remotes_script_isnt_loaded()
    {
        SignIn();

        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Contains("Up Next", Sections(cut, ".app-header .nav")));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "import");
    }
}
