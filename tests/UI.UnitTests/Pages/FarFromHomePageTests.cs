using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Far from home: popular shows led by actors born outside the country the show is set in, and for each country
/// shows are set in, where their casts were born. Anyone may read it, signed in or not.
/// </summary>
public class FarFromHomePageTests : PageTests
{
    private const string Path = "catalog/api/v1/far-from-home";

    private static BornElsewhere Lead(string name, string bornIn) => new(Guid.NewGuid(), name, null, null, bornIn, true);

    private static FarFromHomeShow Show(string title, string setIn, params BornElsewhere[] leads) => new(Guid.NewGuid(), title, null, setIn, leads);

    private static SettingCountry Country(string country, int shows, int cast, int home, params BirthplaceCount[] bornIn) => new(country, shows, cast, home, bornIn);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<FarFromHomePage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page, once its lists are in or have failed.
    /// </summary>
    private IRenderedComponent<FarFromHomePage> Open()
    {
        var cut = Render<FarFromHomePage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_sees_the_lists_without_signing_in()
    {
        Service.Get(Path, new FarFromHome([Show("The Wire", "United States", Lead("Dominic West", "United Kingdom"))], []));

        var cut = Open();

        Assert.Equal(["Leading from elsewhere", "Where the casts were born"], Texts(cut, "h2"));
        Assert.Equal(["The Wire"], Texts(cut, ".length-list a.strong"));
        Assert.DoesNotContain("Sign in", cut.Markup);
        Assert.Equal("discover", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_show_says_where_it_is_set_and_which_of_its_leads_were_born_where_with_links_to_each()
    {
        var west = Lead("Dominic West", "United Kingdom");
        var wire = Show("The Wire", "United States", west, Lead("Idris Elba", "United Kingdom"), Lead("Aidan Gillen", "Ireland"));
        Service.Get(Path, new FarFromHome([wire, Show("Heidi", "Netherlands", Lead("Shirley Temple", "United States"))], []));

        var cut = Open();

        Assert.Equal(
        [
            "The Wire · set in the United States Dominic West, born in the United Kingdom; Idris Elba, born in the United Kingdom; Aidan Gillen, born in Ireland",
            "Heidi · set in the Netherlands Shirley Temple, born in the United States"
        ], Texts(cut, ".length-list li > div:not(.poster)"));
        var row = cut.Find(".length-list li");
        Assert.Equal($"shows/{wire.ShowId}", row.QuerySelector("a.strong")!.GetAttribute("href"));
        Assert.Equal($"people/{west.PersonId}", row.QuerySelector(".small a")!.GetAttribute("href"));
    }

    [Fact]
    public void With_no_leads_found_yet_it_says_settings_are_still_being_looked_up()
    {
        Service.Get(Path, new FarFromHome([], [Country("Canada", 10, 40, 30, new BirthplaceCount("Canada", 30), new BirthplaceCount("United States", 10))]));

        var cut = Open();

        Assert.Contains("None yet: settings are looked up from Wikidata a batch at a time.", Texts(cut, "p.muted"));
        Assert.Empty(cut.FindAll(".length-list li"));
        Assert.Equal(["Set in Canada"], Texts(cut, "h3"));
    }

    [Fact]
    public void With_leads_found_nothing_is_said_of_looking_them_up()
    {
        Service.Get(Path, new FarFromHome([Show("The Wire", "United States", Lead("Dominic West", "United Kingdom"))], []));

        var cut = Open();

        Assert.DoesNotContain("None yet", cut.Markup);
    }

    [Fact]
    public void A_country_says_how_many_shows_and_cast_members_how_many_were_born_there_and_where_the_rest_were()
    {
        Service.Get(Path, new FarFromHome([],
        [
            Country("United Kingdom", 12, 80, 60, new BirthplaceCount("United Kingdom", 60), new BirthplaceCount("Ireland", 15), new BirthplaceCount("Australia", 5)),
            Country("Japan", 10, 30, 29, new BirthplaceCount("Japan", 29), new BirthplaceCount("United States", 1))
        ]));

        var cut = Open();

        Assert.Equal(["Set in the United Kingdom", "Set in Japan"], Texts(cut, "h3"));
        Assert.Equal(["12 shows, 80 cast members: 75% born there.", "10 shows, 30 cast members: 97% born there."], Texts(cut, ".origins-country > p"));
        Assert.Equal(["United Kingdom 60 (75%)", "Ireland 15 (18.8%)", "Australia 5 (6.3%)"], cut.FindAll(".origins-country")[0].QuerySelectorAll("li").Select(Text));
        Assert.Equal(["Japan 29 (96.7%)", "United States 1 (3.3%)"], cut.FindAll(".origins-country")[1].QuerySelectorAll("li").Select(Text));
    }

    [Fact]
    public void A_country_whose_casts_birthplaces_arent_known_says_none_were_born_there_and_lists_none()
    {
        Service.Get(Path, new FarFromHome([], [Country("Iceland", 10, 0, 0)]));

        var cut = Open();

        Assert.Equal(["10 shows, 0 cast members: 0% born there."], Texts(cut, ".origins-country > p"));
        Assert.Empty(cut.FindAll(".origins-country li"));
    }

    [Fact]
    public void The_two_lists_are_named_by_their_headings()
    {
        Service.Get(Path, new FarFromHome([], []));

        var cut = Open();

        Assert.Equal(["Leading from elsewhere", "Where the casts were born"],
            cut.FindAll("section").Select(s => Text(cut.Find($"#{s.GetAttribute("aria-labelledby")}"))));
    }

    [Fact]
    public void Lists_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section"));

        Service.Get(Path, new FarFromHome([Show("The Wire", "United States", Lead("Dominic West", "United Kingdom"))], []));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".length-list li");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact]
    public void With_no_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.StartsWith("Can't connect right now. Check your connection.", Text(cut.WaitForElement("[role=alert]")), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("section"));
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Loading…\" for good and says nothing")]
    public void Lists_the_service_has_no_answer_for_say_so_and_stop_loading()
    {
        // Nothing answers: the client reads the 404 as no lists at all.
        var cut = Render<FarFromHomePage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
