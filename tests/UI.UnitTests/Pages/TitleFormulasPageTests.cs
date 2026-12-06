using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Title formulas: the shows whose episode titles follow a pattern, such as all opening with the same words.
/// </summary>
public class TitleFormulasPageTests : PageTests
{
    private const string Path = "catalog/api/v1/title-formulas";

    private static FormulaShow Show(string title, string prefix, int matching, int titled, string? example = null) => new(Guid.NewGuid(), title, null, prefix, matching, titled, example);

    private IRenderedComponent<TitleFormulasPage> Open()
    {
        var cut = Render<TitleFormulasPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_formula_is_shown_as_its_opening_with_how_many_titles_follow_it()
    {
        Service.Get(Path, new TitleFormulaLists(
            [Show("Friends", "The One", 229, 236, "The One Where Monica Gets a Roommate"), Show("What If...?", "What If...", 26, 26),
             Show("Mr. Robot", "eps1.", 10, 45), Show("Scrubs", "My…", 150, 182)],
            [Show("Stranger Things", "Chapter", 42, 42)], []));

        var cut = Open();

        // One ellipsis whatever the prefix ends with, and a space after a full stop.
        Assert.Equal(["“The One…” · 229 of 236", "“What If…” · all 26", "“eps1. …” · 10 of 45", "“My…” · 150 of 182"],
            cut.FindAll("[aria-labelledby=phrases-title] li > div > .small:not(.muted)").Select(l => l.TextContent));
        Assert.Equal("First: The One Where Monica Gets a Roommate", cut.Find("[aria-labelledby=phrases-title] li > div > .muted").TextContent);
        Assert.Contains("“Chapter…” · all 42", cut.Find("[aria-labelledby=numbered-title]").TextContent);
        Assert.Contains("None right now.", cut.Find("[aria-labelledby=articles-title]").TextContent);
    }

    [Fact]
    public void Lists_that_cant_be_read_say_so()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#phrases-title"));
    }
}
