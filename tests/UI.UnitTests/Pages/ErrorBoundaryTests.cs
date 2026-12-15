using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using TvTracker.UI.Layout;

namespace UI.UnitTests.Pages;

/// <summary>
/// A page that throws takes only itself down: the layout stays, and trying again or going elsewhere brings a page back.
/// </summary>
public class ErrorBoundaryTests : PageTests
{
    private sealed class Breaks : ComponentBase
    {
        public static bool Broken { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (Broken)
            {
                throw new InvalidOperationException("The page broke.");
            }
            builder.AddMarkupContent(0, "<p class=\"fine\">A page</p>");
        }
    }

    private static readonly RenderFragment BreakingPage = b =>
    {
        b.OpenComponent<Breaks>(0);
        b.CloseComponent();
    };

    private IRenderedComponent<MainLayout> Layout(RenderFragment body) => Render<MainLayout>(p => p.Add(l => l.Body, body));

    [Fact]
    public void A_page_that_breaks_leaves_the_header_and_can_be_tried_again()
    {
        Breaks.Broken = true;
        SignIn();

        var cut = Layout(BreakingPage);

        cut.WaitForAssertion(() => Assert.Contains("This page hit a problem", cut.Find(".page-broke").TextContent));
        Assert.NotEmpty(cut.FindAll(".app-header .brand"));

        Breaks.Broken = false;
        cut.Find(".page-broke button").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".fine")));
        Assert.Empty(cut.FindAll(".page-broke"));
    }

    [Fact]
    public void Going_to_another_page_clears_a_page_that_broke()
    {
        Breaks.Broken = true;
        SignIn();
        var cut = Layout(BreakingPage);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".page-broke")));

        cut.Render(p => p.Add(l => l.Body, b => b.AddMarkupContent(0, "<p class=\"other\">Another page</p>")));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".other")));
        Assert.Empty(cut.FindAll(".page-broke"));
    }
}
