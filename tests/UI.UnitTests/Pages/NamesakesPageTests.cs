using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Same name: popular shows that share a title with another, by whether the cast came back, it was made abroad, or
/// years passed.
/// </summary>
public class NamesakesPageTests : PageTests
{
    private const string Path = "catalog/api/v1/namesakes";

    private static readonly Guid Ghosts = Guid.NewGuid(), GhostsUs = Guid.NewGuid(), XFiles = Guid.NewGuid(), Duchovny = Guid.NewGuid(), Anderson = Guid.NewGuid();

    private static NamesakeShow Show(Guid id, string title, int? year, string? country) => new(id, title, null, year, country);

    private static Namesake Other(string title, Guid? showId = null, int? year = null, int? endYear = null, string? network = null, string? country = null,
        string? kind = null, double? rating = null, params SharedActor[] cast) =>
        new($"tvmaze-{title}-{year}", showId, title, null, year, endYear, network, country, null, kind, rating, cast);

    private IRenderedComponent<NamesakesPage> Open()
    {
        var cut = Render<NamesakesPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static string[] Details(IRenderedComponent<NamesakesPage> cut, string section) =>
        [.. cut.FindAll($"[aria-labelledby={section}] ol > li > div > div.small:first-of-type").Select(d => d.TextContent)];

    [Fact]
    public void A_show_is_listed_with_its_namesake_under_the_way_they_share_the_name()
    {
        Service.Get(Path, new NamesakeLists(
            [new(Show(XFiles, "The X-Files", 1993, "US"), Other("The X-Files", year: 2016, endYear: 2018, network: "FOX", country: "US",
                cast: [new(Duchovny, "David Duchovny", "Fox Mulder"), new(Anderson, "Gillian Anderson", "Dana Scully")]))],
            [new(Show(Ghosts, "Ghosts", 2019, "GB"), Other("Ghosts", GhostsUs, 2021, network: "CBS", country: "US", rating: 7.9))],
            []));

        var cut = Open();

        var back = cut.Find("[aria-labelledby=back-title] ul > li");
        Assert.Equal("The X-Files", back.QuerySelector(".namesake-show a")!.TextContent);
        Assert.Equal(" · 1993 · United States", back.QuerySelector(".namesake-show .muted")!.TextContent);
        Assert.Equal($"shows/{XFiles}", back.QuerySelector(".namesake-show a")!.GetAttribute("href"));
        Assert.Equal(["2016–2018 · FOX · United States"], Details(cut, "back-title"));
        var cast = back.QuerySelectorAll("a[href^='people/']");
        Assert.Equal(["David Duchovny", "Gillian Anderson"], cast.Select(a => a.TextContent));
        Assert.Equal([$"people/{Duchovny}", $"people/{Anderson}"], cast.Select(a => a.GetAttribute("href")));
        Assert.Contains("in both", back.TextContent);

        var abroad = cut.Find("[aria-labelledby=abroad-title] ul > li");
        Assert.Equal(" · 2019 · United Kingdom", abroad.QuerySelector(".namesake-show .muted")!.TextContent);
        // No end year yet: still running.
        Assert.Equal(["2021– · CBS · United States · rated 7.9"], Details(cut, "abroad-title"));
        Assert.Equal($"shows/{GhostsUs}", abroad.QuerySelector("ol a.strong")!.GetAttribute("href"));
        Assert.DoesNotContain("Same cast", abroad.TextContent);
        Assert.Contains("None yet.", cut.Find("[aria-labelledby=apart-title]").TextContent);
    }

    [Fact]
    public void A_show_with_several_namesakes_is_one_entry_with_each_under_it()
    {
        var ghosts = Show(Ghosts, "Ghosts", 2019, "GB");
        var office = Show(Guid.NewGuid(), "The Office", 2005, "US");
        Service.Get(Path, new NamesakeLists([],
        [
            new(ghosts, Other("Ghosts", year: 2021, country: "US")),
            new(office, Other("The Office", year: 2001, endYear: 2003, country: "GB")),
            new(ghosts, Other("Ghosts", year: 2022, endYear: 2022, country: "DE"))
        ], []));

        var cut = Open();

        var entries = cut.FindAll("[aria-labelledby=abroad-title] ul > li");
        Assert.Equal(["Ghosts", "The Office"], entries.Select(e => e.QuerySelector(".namesake-show a")!.TextContent));
        // A show that began and ended in one year says the year once.
        Assert.Equal(["2021– · United States", "2022 · Germany"], entries[0].QuerySelectorAll("ol > li > div > div.small").Select(d => d.TextContent));
        Assert.Equal(["2001–2003 · United Kingdom"], entries[1].QuerySelectorAll("ol > li > div > div.small").Select(d => d.TextContent));
    }

    [Fact]
    public void A_namesake_thats_not_in_the_catalog_has_a_search_for_it_instead_of_a_link()
    {
        Service.Get(Path, new NamesakeLists([], [], [new(Show(Ghosts, "Law & Order", 1990, "US"), Other("Law & Order", year: 2010, endYear: 2011))]));

        var cut = Open();

        var other = cut.Find("[aria-labelledby=apart-title] ol > li");
        Assert.Contains("not in the catalog", other.TextContent);
        Assert.Equal(["search?q=Law%20%26%20Order"], other.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_namesake_says_its_kind_unless_scripted_and_only_what_is_known_of_it()
    {
        var show = Show(Ghosts, "Big Brother", 2000, null);
        Service.Get(Path, new NamesakeLists([], [],
        [
            new(show, Other("Big Brother", year: 1999, endYear: 2006, kind: "reality")),
            new(show, Other("Big Brother", year: 1970, endYear: 1970, kind: "scripted")),
            new(show, Other("Big Brother", country: "ZZ"))
        ]));

        var cut = Open();

        // A country code that isn't one is shown as it came.
        Assert.Equal(["1999–2006 · reality", "1970", "year unknown · ZZ"], Details(cut, "apart-title"));
        // The show's own line leaves out the country it doesn't have.
        Assert.Equal(" · 2000", cut.Find("[aria-labelledby=apart-title] .namesake-show .muted").TextContent);
    }

    [Fact]
    public void Lists_with_nothing_in_them_say_they_fill_in()
    {
        Service.Get(Path, new NamesakeLists([], [], []));

        var cut = Open();

        Assert.Equal(["Came back", "Another country", "Years apart"], cut.FindAll("section h2").Select(h => h.TextContent));
        Assert.Equal(3, cut.FindAll("section p.muted").Count(p => p.TextContent.StartsWith("None yet.", StringComparison.Ordinal)));
        Assert.Empty(cut.FindAll("section ul"));
    }

    [Fact]
    public void Lists_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#back-title"));

        Service.Get(Path, new NamesakeLists([new(Show(XFiles, "The X-Files", 1993, "US"), Other("The X-Files", year: 2016, endYear: 2018))], [], []));
        cut.Find("[role=alert] button").Click();

        cut.WaitForElement("[aria-labelledby=back-title] ul");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact]
    public void A_show_with_neither_year_nor_country_is_just_its_title()
    {
        Service.Get(Path, new NamesakeLists([new NamesakePair(Show(Ghosts, "Ghosts", null, null), Other("Ghosts", year: 2019))], [], []));

        var cut = Open();

        Assert.Equal("Ghosts", cut.WaitForElement(".namesake-show").TextContent.Trim());
    }
}
