using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A spoiler on a page that is already open: it hides and shows as the shield is turned on and off elsewhere on the page.
/// </summary>
public class SpoilerTests : PageTests
{
    private IRenderedComponent<Spoiler> Open() =>
        Render<Spoiler>(p => p.Add(s => s.Hidden, true).Add(s => s.Placeholder, "Title hidden").AddChildContent("Rachel leaves her wedding."));

    [Fact]
    public async Task Turning_the_shield_on_hides_a_spoiler_already_on_the_page_and_off_shows_it_again()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        var shield = Services.GetRequiredService<SpoilerShield>();
        var cut = Open();
        Assert.Contains("Rachel leaves her wedding.", cut.Markup);

        await shield.SetAsync(true);

        cut.WaitForAssertion(() => Assert.Equal("Title hidden", cut.Find("button.spoiler-hidden").TextContent));
        Assert.DoesNotContain("Rachel", cut.Markup);

        await shield.SetAsync(false);

        cut.WaitForAssertion(() => Assert.Contains("Rachel leaves her wedding.", cut.Markup));
    }

    [Fact]
    public async Task What_isnt_a_spoiler_for_the_member_stays_shown_with_the_shield_on()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        var cut = Render<Spoiler>(p => p.Add(s => s.Hidden, false).AddChildContent("Rachel leaves her wedding."));

        await Services.GetRequiredService<SpoilerShield>().SetAsync(true);

        Assert.Contains("Rachel leaves her wedding.", cut.Markup);
        Assert.Empty(cut.FindAll("button.spoiler-hidden"));
    }
}
