using Bunit;
using TvTracker.UI.Layout;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Where the privacy policy and the terms are linked: in Settings for anyone, and in every page's footer only
/// while signed out, when there is no way to Settings and both must be readable before signing up.
/// </summary>
public class LegalLinksTests : PageTests
{
    private IRenderedComponent<MainLayout> Layout() => Render<MainLayout>(p => p.Add(l => l.Body, b => b.AddMarkupContent(0, "<p>A page</p>")));

    [Fact]
    public void Signed_out_every_pages_footer_links_them()
    {
        var cut = Layout();

        cut.WaitForAssertion(() => Assert.Equal(["privacy", "terms"], cut.FindAll(".app-footer .footer-links a").Select(a => a.GetAttribute("href"))));
    }

    [Fact]
    public void Signed_in_the_footer_leaves_them_to_settings()
    {
        SignIn();

        var cut = Layout();

        cut.WaitForElement(".app-footer");
        Assert.Empty(cut.FindAll(".app-footer .footer-links"));
        Assert.DoesNotContain(cut.FindAll(".app-footer a"), a => a.GetAttribute("href") is "privacy" or "terms");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Settings_links_them_for_anyone_and_its_way_around_goes_to_them(bool signedIn)
    {
        if (signedIn)
        {
            SignIn();
        }

        var cut = Render<Settings>();

        cut.WaitForAssertion(() => Assert.Equal(["privacy", "terms"], cut.FindAll("#legal a").Select(a => a.GetAttribute("href"))));
        Assert.Contains(cut.FindAll(".settings-jump a"), a => a.GetAttribute("href") == "settings#legal");
    }
}
