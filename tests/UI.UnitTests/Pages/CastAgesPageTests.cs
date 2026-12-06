using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Cast ages: the shows whose cast grew up on screen, and the youngest and oldest casts.
/// </summary>
public class CastAgesPageTests : PageTests
{
    private const string Path = "catalog/api/v1/cast-ages";

    private static CastAge Member(string name, int start, int latest) => new(Guid.NewGuid(), name, null, null, latest, start, true, null);

    private static CastAgeShow Show(string title, int first, int last, int? median, params CastAge[] members) => new(Guid.NewGuid(), title, null, first, last, median, members);

    private IRenderedComponent<CastAgesPage> Open()
    {
        var cut = Render<CastAgesPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_cast_that_grew_up_is_listed_with_each_age_then_and_now()
    {
        Service.Get(Path, new CastAgeLists(
            [Show("Stranger Things", 2016, 2025, null, Member("Millie Bobby Brown", 12, 21), Member("Noah Schnapp", 11, 21))],
            [Show("Bluey Live", 2024, 2024, 9)], [Show("The Golden Girls", 1985, 1992, 68)]));

        var cut = Open();

        var grew = cut.Find("[aria-labelledby=grew-title] li").TextContent;
        Assert.Contains("2016–2025", grew);
        Assert.Contains("Millie Bobby Brown 12 → 21, Noah Schnapp 11 → 21", grew);
        // One year is said once, not as a range.
        Assert.Equal("Median age 9 · 2024", cut.Find("[aria-labelledby=young-title] li > div > .small").TextContent);
        Assert.Equal("Median age 68 · 1985–1992", cut.Find("[aria-labelledby=old-title] li > div > .small").TextContent);
    }

    [Fact]
    public void Lists_with_nothing_in_them_say_so()
    {
        Service.Get(Path, new CastAgeLists([], [], []));

        var cut = Open();

        Assert.Equal(3, cut.FindAll("p.muted").Count(p => p.TextContent == "None right now."));
    }

    [Fact]
    public void Lists_that_cant_be_read_say_so()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#grew-title"));
    }
}
