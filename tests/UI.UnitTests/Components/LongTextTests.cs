using Bunit;
using TvTracker.UI.Components;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A description a phone shows the start of: all of the text is always on the page, and a button opens and closes it.
/// </summary>
public class LongTextTests : PageTests
{
    [Fact]
    public void A_short_text_has_no_button()
    {
        var cut = Render<LongText>(p => p.Add(t => t.Text, "Six friends in New York."));

        Assert.Equal("Six friends in New York.", cut.Find("p").TextContent);
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_long_text_opens_and_closes()
    {
        var text = new string('a', 400);
        var cut = Render<LongText>(p => p.Add(t => t.Text, text));

        Assert.Equal(text, cut.Find(".long-text:not(.open) p").TextContent);
        Assert.Equal(("More", "false"), (cut.Find("button").TextContent, cut.Find("button").GetAttribute("aria-expanded")));

        cut.Find("button").Click();
        Assert.Single(cut.FindAll(".long-text.open"));
        Assert.Equal(("Less", "true"), (cut.Find("button").TextContent, cut.Find("button").GetAttribute("aria-expanded")));

        cut.Find("button").Click();
        Assert.Empty(cut.FindAll(".long-text.open"));
    }
}
