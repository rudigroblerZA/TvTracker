using System.Net;
using Bunit;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;

namespace UI.UnitTests.Pages;

/// <summary>
/// The landing page, for someone who isn't signed in: the catalog's own search answering, and the catalog's own
/// nanogenres, universes and numbers where their features are on and the catalog can be reached.
/// </summary>
public class WelcomeTests : PageTests
{
    private const string Shows = "catalog/api/v1/shows";

    private static readonly Guid Brooklyn = Guid.NewGuid(), Arrowverse = Guid.NewGuid();

    private static readonly string[] Comedy = ["Comedy"];

    private static PagedResult<ShowSummary> Found(params ShowSummary[] shows) => new(shows, 1, 24, shows.Length);

    private static ShowSummary NineNine => new(Brooklyn, "Brooklyn Nine-Nine", null, 2013, ShowStatus.Ended, "NBC", Comedy);

    private void InTheCatalog()
    {
        Service.Get("catalog/api/v1/numbers", new CatalogNumbers(1200, 48000, 9000));
        Service.Get("catalog/api/v1/nanogenres", new[] { new NanogenreSummary("workplace-comedy", "Workplace comedy", 12, []), new NanogenreSummary("space-opera", "Space opera", 30, []) });
        Service.Get("catalog/api/v1/universes", new[] { new UniverseSummary(Arrowverse, "Arrowverse", 6, 40, 2012, 2023, []), new UniverseSummary(Guid.NewGuid(), "One Chicago", 4, 30, 2012, null, []) });
    }

    [Fact]
    public void The_search_starts_with_an_example_and_shows_what_the_catalog_finds_for_it()
    {
        Service.Get(Shows, Found(NineNine));

        var cut = Render<Welcome>();

        var hit = cut.WaitForElement("a.lp-search-hit");
        Assert.Equal(($"shows/{Brooklyn}", "Brooklyn Nine-Nine"), (hit.GetAttribute("href"), hit.QuerySelector(":scope > span")!.TextContent));
        Assert.Contains("search=buddy%20cop", Assert.Single(Service.Queries(Shows)));
        Assert.Contains("lp-example-on", cut.FindAll("button.lp-example")[0].ClassName);
    }

    [Fact]
    public void A_search_of_the_visitors_own_is_asked_and_one_that_finds_nothing_says_so()
    {
        Service.Get(Shows, Found(NineNine));
        var cut = Render<Welcome>();
        cut.WaitForElement("a.lp-search-hit");
        Service.Get(Shows, Found());

        cut.Find(".lp-search-form input").Input("talking horse");
        cut.Find(".lp-search-form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Nothing fits \u201ctalking horse\u201d yet.", cut.Find(".lp-search-results").TextContent));
        Assert.Contains("search=talking%20horse", Service.Queries(Shows)[^1]);
    }

    [Fact]
    public void A_search_that_isnt_answering_says_so_and_points_to_the_search_page()
    {
        Service.Fails(HttpMethod.Get, Shows, HttpStatusCode.ServiceUnavailable);

        var cut = Render<Welcome>();

        cut.WaitForAssertion(() => Assert.Contains("Search isn't answering right now.", cut.Find(".lp-search-results").TextContent));
        Assert.Equal("search?q=buddy%20cop", cut.Find(".lp-search-results a").GetAttribute("href"));
    }

    [Fact]
    public void Nanogenres_and_universes_are_shown_from_the_catalog_when_their_features_are_on()
    {
        FlagsOn.Add(FeatureFlags.Nanogenres);
        FlagsOn.Add(FeatureFlags.Universes);
        InTheCatalog();

        var cut = Render<Welcome>();

        cut.WaitForElement(".lp-cloud");
        Assert.Equal(["nanogenres/space-opera", "nanogenres/workplace-comedy"], cut.FindAll("a.lp-cloud-tag").Select(a => a.GetAttribute("href")).Order());
        Assert.Contains("2 universes linking 10 shows.", cut.Find(".lp-galaxy").ParentElement!.TextContent.ReplaceLineEndings(" "));
        Assert.Equal($"universes/{Arrowverse}", cut.Find(".lp-galaxy svg a").GetAttribute("href"));
        Assert.Contains("1,200", cut.Find(".lp-numbers").TextContent);
    }

    [Fact]
    public void A_feature_that_is_off_isnt_talked_about_or_asked_for()
    {
        InTheCatalog();

        var cut = Render<Welcome>();

        cut.WaitForElement(".lp-numbers");
        Assert.Empty(cut.FindAll(".lp-cloud, .lp-galaxy"));
        Assert.DoesNotContain(Service.Calls, c => c.EndsWith("/nanogenres", StringComparison.Ordinal) || c.EndsWith("/universes", StringComparison.Ordinal));
    }

    [Fact]
    public void The_page_stands_without_the_catalog()
    {
        Service.Unreachable = true;

        var cut = Render<Welcome>();

        cut.WaitForAssertion(() => Assert.Contains("Search isn't answering right now.", cut.Markup));
        Assert.NotEmpty(cut.FindAll(".lp-hero h1"));
        Assert.Empty(cut.FindAll(".lp-numbers, .lp-cloud, .lp-galaxy"));
    }
}
