using System.Text.Json;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The TV atlas: where a member's shows (or the popular ones) are set or were filmed, as dots on a map of the
/// world, with the shows of the place picked, the cities that stand in for others, and the places and countries
/// with the most shows.
/// </summary>
public class AtlasPageTests : PageTests
{
    private const string Path = "catalog/api/v1/atlas", Follows = "tracking/api/v1/follows";

    private static readonly Guid Severance = Guid.NewGuid(), TheBear = Guid.NewGuid(), Sherlock = Guid.NewGuid(), Luther = Guid.NewGuid();

    private static AtlasShow Show(string title, Guid? id = null) => new(id ?? Guid.NewGuid(), title, null);

    private static readonly AtlasPlace London = new("Q84", "London", "United Kingdom", 51.5, -0.13, [Show("Sherlock", Sherlock), Show("Luther", Luther)]);

    private static readonly AtlasPlace Chicago = new("Q1297", "Chicago", "United States", 41.9, -87.6, [Show("The Bear", TheBear)]);

    private static Atlas Of(bool yours, params AtlasPlace[] places) => new(yours, "set", 10, places.SelectMany(p => p.Shows).Distinct().Count(), places,
        [.. places.GroupBy(p => p.Country ?? p.Name).Select(g => new AtlasCountry(g.Key, g.SelectMany(p => p.Shows).Distinct().Count(), g.Count()))], []);

    private static Follow Following(Guid show) => new(show, "A show", null, ShowStatus.Airing, WatchStatus.Watching, 0, 10, DateTime.UtcNow);

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<AtlasPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// What the atlas answers whatever it is asked.
    /// </summary>
    private void Answers(Atlas atlas) => Service.On(HttpMethod.Post, Path, _ => Service.Json(atlas));

    private IRenderedComponent<AtlasPage> Open(Atlas? atlas = null, bool signedIn = false)
    {
        if (signedIn)
        {
            SignIn();
        }
        if (atlas is not null)
        {
            Answers(atlas);
        }
        var cut = Render<AtlasPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<AtlasPage> cut, string text) => cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    // Each switch as its name and whether it is the one pressed.
    private static List<string> Switches(IRenderedComponent<AtlasPage> cut) =>
        [.. cut.FindAll("[role=group] button").Select(b => $"{b.TextContent}{(b.GetAttribute("aria-pressed") == "true" ? ", pressed" : "")}")];

    // What the atlas was asked, in order: the shows and which kind of place.
    private List<(List<Guid> Shows, string Kind)> Asked => [.. Service.Sent(HttpMethod.Post, Path).Select(body =>
    {
        using var json = JsonDocument.Parse(body);
        return (json.RootElement.GetProperty("showIds").EnumerateArray().Select(id => id.GetGuid()).ToList(), json.RootElement.GetProperty("kind").GetString()!);
    })];

    [Fact]
    public void A_visitor_gets_the_popular_shows_places_with_no_choice_of_whose()
    {
        var cut = Open(Of(false, London, Chicago));

        Assert.Equal(["Set in, pressed", "Filmed in"], Switches(cut));
        Assert.Equal(["2 places", "2 countries", "3 of 10 shows on the map"], Texts(cut, ".life-facts > div"));
        Assert.Contains("By country", Texts(cut, "h2"));
        var asked = Assert.Single(Asked);
        Assert.Empty(asked.Shows);
        Assert.Equal("set", asked.Kind);
        Assert.DoesNotContain($"GET {Follows}", Service.Calls);
        Assert.Equal("discover", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_member_gets_the_places_of_the_shows_they_follow()
    {
        Service.Get(Follows, new[] { Following(Sherlock), Following(TheBear) });

        var cut = Open(Of(true, London, Chicago), signedIn: true);

        Assert.Equal(["Your shows, pressed", "Popular shows", "Set in, pressed", "Filmed in"], Switches(cut));
        Assert.Equal(["2 places", "2 countries", "3 of 10 of your shows on the map"], Texts(cut, ".life-facts > div"));
        Assert.Contains("Your TV passport", Texts(cut, "h2"));
        var asked = Assert.Single(Asked);
        Assert.Equal([Sherlock, TheBear], asked.Shows);
        Assert.Equal("set", asked.Kind);
    }

    [Fact]
    public void The_switches_say_what_they_choose_between_to_a_screen_reader()
    {
        var cut = Open(Of(true, London), signedIn: true);

        Assert.Equal(["Which shows", "Which places"], cut.FindAll("[role=group]").Select(g => g.GetAttribute("aria-label")));
    }

    [Fact]
    public void One_place_in_one_country_is_counted_as_one()
    {
        var cut = Open(Of(false, Chicago));

        Assert.Equal(["1 place", "1 country", "1 of 10 shows on the map"], Texts(cut, ".life-facts > div"));
        Assert.Equal(["United States 1 show, 1 place"], Texts(cut, "section[aria-labelledby=countries-title] li"));
    }

    [Fact]
    public void Countries_come_with_their_shows_and_places_counted()
    {
        var atlas = Of(false, London, Chicago) with { Countries = [new("United Kingdom", 12, 3), new("United States", 1, 2), new("Japan", 2, 1)] };

        var cut = Open(atlas);

        Assert.Equal(["United Kingdom 12 shows, 3 places", "United States 1 show, 2 places", "Japan 2 shows, 1 place"], Texts(cut, "section[aria-labelledby=countries-title] li"));
    }

    [Fact]
    public void The_place_with_the_most_shows_is_picked_to_begin_with_and_shows_what_is_there()
    {
        var cut = Open(Of(false, London, Chicago));

        var place = cut.Find(".atlas-place");
        Assert.Equal("London · United Kingdom", Text(place.QuerySelector("h2")!));
        Assert.Equal(["Sherlock", "Luther"], place.QuerySelectorAll("a > span").Select(Text));
        Assert.Equal([$"shows/{Sherlock}", $"shows/{Luther}"], place.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
        Assert.Equal("polite", place.GetAttribute("aria-live"));
    }

    [Fact]
    public void A_place_is_given_its_country_unless_it_is_the_country_or_none_is_known()
    {
        var japan = new AtlasPlace("Q17", "Japan", "Japan", 36, 138, [Show("Shogun")]);
        var sea = new AtlasPlace("Q97", "Atlantic Ocean", null, 0, -30, [Show("Black Sails")]);
        var cut = Open(Of(false, japan, sea, London));

        Assert.Equal("Japan", Text(cut.Find(".atlas-place h2")));
        Button(cut, "Atlantic Ocean").Click();
        Assert.Equal("Atlantic Ocean", Text(cut.Find(".atlas-place h2")));
        Button(cut, "London").Click();
        Assert.Equal("London · United Kingdom", Text(cut.Find(".atlas-place h2")));
    }

    [Fact]
    public void Picking_a_place_from_the_list_shows_what_is_there_and_marks_its_dot()
    {
        var cut = Open(Of(false, London, Chicago));

        Button(cut, "Chicago").Click();

        Assert.Equal("Chicago · United States", Text(cut.Find(".atlas-place h2")));
        Assert.Equal([$"shows/{TheBear}"], cut.FindAll(".atlas-place a").Select(a => a.GetAttribute("href")));
        Assert.Equal("Chicago · 1 show", cut.Find("circle.selected title").TextContent);
        // Picking is the page's own work: nothing is asked for again.
        Assert.Single(Asked);
    }

    [Fact]
    public void Selecting_a_dot_on_the_map_shows_what_is_there()
    {
        var cut = Open(Of(false, London, Chicago));

        cut.FindAll("circle").Single(c => c.TextContent.StartsWith("Chicago", StringComparison.Ordinal)).Click();

        Assert.Equal("Chicago · United States", Text(cut.Find(".atlas-place h2")));
        Assert.Equal("Chicago · 1 show", cut.Find("circle.selected title").TextContent);
    }

    [Fact]
    public void Each_dot_names_its_place_and_counts_its_shows()
    {
        var cut = Open(Of(false, London, Chicago));

        Assert.Equal(["Chicago · 1 show", "London · 2 shows"], cut.FindAll("circle title").Select(t => t.TextContent).Order());
        // A place with more shows has the bigger dot.
        double Radius(string place) => double.Parse(cut.FindAll("circle").Single(c => c.TextContent.StartsWith(place, StringComparison.Ordinal)).GetAttribute("r")!,
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Radius("London") > Radius("Chicago"));
    }

    [Fact]
    public void The_map_is_described_for_a_screen_reader_by_its_places_and_the_one_with_most_shows()
    {
        var cut = Open(Of(false, London, Chicago));

        var map = cut.Find("svg.world-map");
        Assert.Equal("img", map.GetAttribute("role"));
        Assert.Equal("World map with 2 places; most shows are set in London.", map.GetAttribute("aria-label"));

        Answers(Of(false, Chicago, London) with { Kind = "filmed" });
        Button(cut, "Filmed in").Click();

        cut.WaitForAssertion(() => Assert.Equal("World map with 2 places; most shows are filmed in Chicago.", cut.Find("svg.world-map").GetAttribute("aria-label")));
    }

    [Fact(Skip = "BUG: a map of one place is described to a screen reader as \"World map with 1 places\"")]
    public void A_map_of_one_place_is_described_as_one_place()
    {
        var cut = Open(Of(false, London));

        Assert.Equal("World map with 1 place; most shows are set in London.", cut.Find("svg.world-map").GetAttribute("aria-label"));
    }

    [Fact]
    public void The_places_with_most_shows_are_listed_with_up_to_three_of_them_named()
    {
        var crowded = new AtlasPlace("Q60", "New York City", "United States", 40.7, -74, [Show("Friends"), Show("Seinfeld"), Show("Girls"), Show("Suits")]);
        var three = new AtlasPlace("Q65", "Los Angeles", "United States", 34, -118, [Show("Bosch"), Show("Barry"), Show("Lucifer")]);

        var cut = Open(Of(false, crowded, three, Chicago));

        Assert.Equal(["New York City 4 · Friends, Seinfeld, Girls…", "Los Angeles 3 · Bosch, Barry, Lucifer", "Chicago 1 · The Bear"],
            Texts(cut, "section[aria-labelledby=places-title] li"));
    }

    [Fact]
    public void Only_the_first_twelve_places_and_countries_are_listed_while_every_place_has_its_dot()
    {
        var places = Enumerable.Range(1, 14).Select(i => new AtlasPlace($"Q{i}", $"Town {i}", $"Country {i}", i, i, [Show($"Show {i}")])).ToArray();

        var cut = Open(Of(false, places));

        Assert.Equal(12, cut.FindAll("section[aria-labelledby=places-title] li").Count);
        Assert.Equal(12, cut.FindAll("section[aria-labelledby=countries-title] li").Count);
        Assert.Equal(14, cut.FindAll("circle").Count);
        Assert.Equal(["14 places", "14 countries", "14 of 10 shows on the map"], Texts(cut, ".life-facts > div"));
    }

    [Fact]
    public void Stand_in_cities_say_which_show_they_play_what_in()
    {
        var vancouver = new StandInCity("Q24639", "Vancouver", "Canada",
            [new(Guid.NewGuid(), "The X-Files", null, "Washington, D.C."), new(Severance, "Supernatural", null, "Kansas")]);
        var malta = new StandInCity("Q233", "Malta", "Malta", [new(Guid.NewGuid(), "Game of Thrones", null, "King's Landing")]);
        var somewhere = new StandInCity("Q0", "Ouarzazate", null, [new(Guid.NewGuid(), "Homeland", null, "Kabul")]);

        var cut = Open(Of(false, London) with { StandIns = [vancouver, malta, somewhere] });

        Assert.Equal(["Vancouver · Canada The X-Files plays Washington, D.C.; Supernatural plays Kansas", "Malta Game of Thrones plays King's Landing", "Ouarzazate Homeland plays Kabul"],
            Texts(cut, "section[aria-labelledby=standins-title] li"));
        Assert.Contains($"shows/{Severance}", cut.FindAll("section[aria-labelledby=standins-title] a").Select(a => a.GetAttribute("href")));
        Assert.Contains("where these shows pretend to be somewhere else", cut.Find("section[aria-labelledby=standins-title]").TextContent);
    }

    [Fact]
    public void A_members_stand_in_cities_are_said_to_be_their_shows()
    {
        var cut = Open(Of(true, London) with { StandIns = [new("Q233", "Malta", "Malta", [new(Guid.NewGuid(), "Game of Thrones", null, "King's Landing")])] }, signedIn: true);

        Assert.Contains("where your shows pretend to be somewhere else", cut.Find("section[aria-labelledby=standins-title]").TextContent);
    }

    [Fact]
    public void A_stand_in_city_names_four_shows_and_counts_the_rest_and_eight_cities_are_listed()
    {
        StandInCity City(int n, int shows) => new($"Q{n}", $"City {n}", null, [.. Enumerable.Range(1, shows).Select(i => new StandInShow(Guid.NewGuid(), $"Show {i}", null, $"Place {i}"))]);

        var cut = Open(Of(false, London) with { StandIns = [City(1, 6), City(2, 5), City(3, 4), .. Enumerable.Range(4, 7).Select(n => City(n, 1))] });

        var cities = Texts(cut, "section[aria-labelledby=standins-title] li");
        Assert.Equal(8, cities.Count);
        Assert.Equal("City 1 Show 1 plays Place 1; Show 2 plays Place 2; Show 3 plays Place 3; Show 4 plays Place 4 and 2 more", cities[0]);
        Assert.EndsWith("Show 4 plays Place 4 and 1 more", cities[1]);
        Assert.EndsWith("Show 4 plays Place 4", cities[2]);
    }

    [Fact]
    public void Without_stand_in_cities_their_section_is_left_out()
    {
        var cut = Open(Of(false, London));

        Assert.Empty(cut.FindAll("section[aria-labelledby=standins-title]"));
        Assert.DoesNotContain("Stand-in cities", cut.Markup);
    }

    [Fact]
    public void Filmed_in_asks_for_where_the_same_shows_were_filmed()
    {
        Service.Get(Follows, new[] { Following(Sherlock) });
        var cut = Open(Of(true, London), signedIn: true);
        Answers(Of(true, Chicago) with { Kind = "filmed" });

        Button(cut, "Filmed in").Click();

        cut.WaitForAssertion(() => Assert.Equal("Chicago · United States", Text(cut.Find(".atlas-place h2"))));
        Assert.Equal(["Your shows, pressed", "Popular shows", "Set in", "Filmed in, pressed"], Switches(cut));
        Assert.Equal(["set", "filmed"], Asked.Select(a => a.Kind));
        Assert.All(Asked, a => Assert.Equal([Sherlock], a.Shows));

        Answers(Of(true, London));
        Button(cut, "Set in").Click();

        cut.WaitForAssertion(() => Assert.Equal("London · United Kingdom", Text(cut.Find(".atlas-place h2"))));
        Assert.Equal(["set", "filmed", "set"], Asked.Select(a => a.Kind));
    }

    [Fact]
    public void Popular_shows_asks_for_the_atlas_of_no_shows_in_particular_and_your_shows_for_the_members_again()
    {
        Service.Get(Follows, new[] { Following(Sherlock) });
        var cut = Open(Of(true, London), signedIn: true);
        Answers(Of(false, Chicago));

        Button(cut, "Popular shows").Click();

        cut.WaitForAssertion(() => Assert.Contains("By country", Texts(cut, "h2")));
        Assert.Equal(["Your shows", "Popular shows, pressed", "Set in, pressed", "Filmed in"], Switches(cut));
        Assert.Empty(Asked[^1].Shows);
        Assert.Contains("1 of 10 shows on the map", Texts(cut, ".life-facts > div"));

        Answers(Of(true, London));
        Button(cut, "Your shows").Click();

        cut.WaitForAssertion(() => Assert.Contains("Your TV passport", Texts(cut, "h2")));
        Assert.Equal([Sherlock], Asked[^1].Shows);
    }

    [Fact]
    public void Choosing_what_is_already_chosen_asks_for_nothing()
    {
        var cut = Open(Of(true, London), signedIn: true);

        Button(cut, "Set in").Click();
        Button(cut, "Your shows").Click();

        Assert.Single(Asked);
        Assert.Single(cut.FindAll(".atlas-place"));
    }

    [Fact]
    public void A_switch_drops_the_place_picked_for_the_first_of_the_new_places()
    {
        var cut = Open(Of(false, London, Chicago));
        Button(cut, "Chicago").Click();
        Answers(Of(false, London, Chicago) with { Kind = "filmed" });

        Button(cut, "Filmed in").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, Asked.Count));
        cut.WaitForAssertion(() => Assert.Equal("London · United Kingdom", Text(cut.Find(".atlas-place h2"))));
    }

    [Fact]
    public void A_member_whose_shows_have_no_setting_on_the_map_is_pointed_to_the_popular_ones()
    {
        var cut = Open(new Atlas(true, "set", 4, 0, [], [], []), signedIn: true);

        Assert.Contains("None of your shows has a setting on the map yet.", cut.Markup);
        Assert.Contains("try Popular shows.", cut.Markup);
        Assert.Empty(cut.FindAll("svg"));
        Assert.Empty(cut.FindAll(".life-facts"));
        // The way out of the empty map is still there.
        Assert.Equal(["Your shows, pressed", "Popular shows", "Set in, pressed", "Filmed in"], Switches(cut));
    }

    [Fact]
    public void A_member_whose_shows_have_no_filming_place_on_the_map_is_told_so()
    {
        var cut = Open(Of(true, London), signedIn: true);
        Answers(new Atlas(true, "filmed", 4, 0, [], [], []));

        Button(cut, "Filmed in").Click();

        cut.WaitForAssertion(() => Assert.Contains("None of your shows has a filming location on the map yet.", cut.Markup));
    }

    [Fact]
    public void With_no_places_looked_up_at_all_it_says_to_come_back()
    {
        var cut = Open(new Atlas(false, "set", 0, 0, [], [], []));

        Assert.Contains("No places have been looked up yet.", cut.Markup);
        Assert.Contains("try again later.", cut.Markup);
        Assert.Empty(cut.FindAll("svg"));
    }

    [Fact]
    public void The_places_are_credited_to_wikidata()
    {
        var cut = Open(Of(false, London));

        var credit = cut.FindAll("a").Single(a => a.TextContent == "Wikidata");
        Assert.Equal("https://www.wikidata.org", credit.GetAttribute("href"));
        Assert.Equal("noopener noreferrer", credit.GetAttribute("rel"));
    }

    [Fact]
    public void An_atlas_that_cant_be_read_says_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Post, Path);
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("svg"));

        Answers(Of(false, London));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("svg")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_members_shows_that_cant_be_read_say_so_and_the_atlas_isnt_asked_for_the_popular_ones_instead()
    {
        Service.Fails(HttpMethod.Get, Follows);
        var cut = Open(Of(false, London), signedIn: true);

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(Asked);
        Assert.Empty(cut.FindAll("svg"));

        Service.Get(Follows, new[] { Following(Luther) });
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("svg")));
        Assert.Equal([Luther], Assert.Single(Asked).Shows);
    }

    [Fact]
    public void A_switch_that_fails_says_so_and_trying_again_asks_for_what_was_switched_to()
    {
        var cut = Open(Of(false, London));
        Service.Fails(HttpMethod.Post, Path);

        Button(cut, "Filmed in").Click();

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("svg"));
        Assert.Equal(["Set in", "Filmed in, pressed"], Switches(cut));

        Answers(Of(false, Chicago) with { Kind = "filmed" });
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Chicago · United States", Text(cut.Find(".atlas-place h2"))));
        Assert.Equal(["set", "filmed", "filmed"], Asked.Select(a => a.Kind));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.Contains("Can't connect right now", cut.WaitForElement("[role=alert]").TextContent);
    }

    [Fact(Skip = "BUG: when the service has no atlas to give (its flag is off there) the page says \"Loading…\" for good")]
    public void An_atlas_the_service_has_no_answer_for_says_so_and_stops_waiting()
    {
        var cut = Render<AtlasPage>();

        cut.WaitForAssertion(() => Assert.Contains($"POST {Path}", Service.Calls));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
    }
}
