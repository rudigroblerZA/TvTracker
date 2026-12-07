using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Blend: two shows picked by title, and the shows that sit between them, leaning to one or the other; the picks
/// and the lean are held in the address, so a blend can be shared.
/// </summary>
public class BlendPageTests : PageTests
{
    private const string Blends = "catalog/api/v1/shows/blend";

    private const string Suggest = "catalog/api/v1/shows/suggest";

    // The picker waits for a pause in typing before it asks, so its suggestions are waited for with room to spare.
    private static readonly TimeSpan Typing = TimeSpan.FromSeconds(10);

    private static readonly ShowSummary BreakingBad = new(Guid.NewGuid(), "Breaking Bad", null, 2008, ShowStatus.Ended, "AMC", ["Crime", "Drama"]);

    private static readonly ShowSummary TheOffice = new(Guid.NewGuid(), "The Office", null, 2005, ShowStatus.Ended, "NBC", ["Comedy"]);

    private static ShowSummary Show(string title, int? year = null, string? network = null) => new(Guid.NewGuid(), title, null, year, ShowStatus.Ended, network, []);

    private static BlendMatch Match(ShowSummary show, int likeA = 50, string[]? fromA = null, string[]? fromB = null, string[]? fromBoth = null) =>
        new(show, 80, likeA, fromA ?? [], fromB ?? [], fromBoth ?? []);

    private static Blend Of(IReadOnlyList<BlendMatch> matches, bool indexed = true, bool loose = false) => new(BreakingBad, TheOffice, 50, indexed, matches, loose);

    private static string Both => $"blend?a={BreakingBad.Id}&b={TheOffice.Id}";

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// What the catalog knows of a show by its id, which the page asks for a show the address names.
    /// </summary>
    private void Knows(ShowSummary show) => Service.Get($"catalog/api/v1/shows/{show.Id}", new ShowDetail(show.Id, show.Title, null, null, null,
        show.Year is { } year ? new DateOnly(year, 1, 20) : null, show.Status, show.Network, show.Genres, [], [], "US", [], null, null, null));

    private void Suggests(string term, params ShowSummary[] shows) => Service.Get($"{Suggest}?q={Uri.EscapeDataString(term)}", shows);

    /// <summary>
    /// The page at <paramref name="address"/>, once whatever it names is in.
    /// </summary>
    private IRenderedComponent<BlendPage> Open(string address = "blend")
    {
        Address.NavigateTo(address);
        var cut = Render<BlendPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Blending…", cut.Markup));
        return cut;
    }

    private static List<string> Picked(IRenderedComponent<BlendPage> cut) => [.. cut.FindAll(".show-picker-chosen .strong").Select(t => t.TextContent)];

    private static List<string> Cards(IRenderedComponent<BlendPage> cut) => [.. cut.FindAll(".show-card-title").Select(t => t.TextContent)];

    private static IElement Button(IRenderedComponent<BlendPage> cut, string text) => cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    [Fact]
    public void With_nothing_picked_it_offers_pairs_to_try_and_asks_for_no_blend()
    {
        var cut = Open();

        Assert.Equal(["Breaking Bad × The Office", "NCIS × Friends", "Game of Thrones × Friends", "Squid Game × Love Is Blind"],
            cut.FindAll(".blend-examples button").Select(b => b.TextContent));
        Assert.Equal(2, cut.FindAll("input[type=search]").Count);
        Assert.Empty(cut.FindAll("input[type=range]"));
        Assert.Empty(Service.Queries(Blends));
    }

    [Fact]
    public void Two_shows_in_the_address_are_blended_evenly_and_each_match_says_what_it_takes_from_which()
    {
        var barry = Show("Barry", 2018, "HBO");
        Service.Get(Blends, Of(
        [
            Match(barry, likeA: 70, fromA: ["Crime"], fromB: ["Comedy", "Workplace"], fromBoth: ["Drama"]),
            Match(Show("Fargo", 2014), likeA: 55, fromBoth: ["Drama", "Dark"]),
            Match(Show("Weeds"), fromA: ["Crime"])
        ]));

        var cut = Open(Both);

        Assert.Equal($"a={BreakingBad.Id}&b={TheOffice.Id}&lean=50", Assert.Single(Service.Queries(Blends)));
        Assert.Equal(["Breaking Bad", "The Office"], Picked(cut));
        Assert.Empty(cut.FindAll(".blend-examples"));
        var cards = cut.FindAll("a.show-card");
        Assert.Equal(["Barry", "Fargo", "Weeds"], Cards(cut));
        // The link says where the show was found, so a follow from there counts as the blend's.
        Assert.Equal($"shows/{barry.Id}?from=blend", cards[0].GetAttribute("href"));
        Assert.Equal(["2018 · HBO", "Crime from Breaking Bad · Comedy, Workplace from The Office"], cards[0].QuerySelectorAll(".muted.small").Select(l => l.TextContent));
        Assert.Equal("70% Breaking Bad, 30% The Office", cards[0].QuerySelector(".blend-bar")!.GetAttribute("title"));
        // What both have is the reason only when neither gives one of its own.
        Assert.Equal(["2014", "Drama, Dark, like both"], cards[1].QuerySelectorAll(".muted.small").Select(l => l.TextContent));
        Assert.Equal(["Crime from Breaking Bad"], cards[2].QuerySelectorAll(".muted.small").Select(l => l.TextContent));
        // Neither flag is on: no way to a mixtape or a taste match.
        Assert.Empty(cut.FindAll("a[href=mixtape]"));
        Assert.DoesNotContain("Match your whole taste", cut.Markup);
    }

    [Fact]
    public void A_match_with_no_genre_in_common_gives_no_reason()
    {
        Service.Get(Blends, Of([Match(Show("Barry"))]));

        var cut = Open(Both);

        Assert.Equal(["Barry"], Cards(cut));
        Assert.Empty(cut.FindAll("a.show-card .muted.small"));
    }

    [Fact]
    public void Shows_with_little_in_common_are_blended_with_a_word_that_the_matches_are_loose()
    {
        Service.Get(Blends, Of([Match(Show("Barry"))], loose: true));

        var cut = Open(Both);

        Assert.Contains("These two don't have much in common", cut.Find(".notice").TextContent);
        Assert.Equal(["Barry"], Cards(cut));
    }

    [Fact]
    public void A_show_not_yet_indexed_says_to_try_again_and_shows_no_matches()
    {
        FlagsOn.Add(FeatureFlags.TasteMatch);
        Service.Get(Blends, Of([], indexed: false));

        var cut = Open(Both);

        Assert.Contains("still being indexed", cut.Find(".notice").TextContent);
        Assert.Empty(cut.FindAll(".card-grid"));
        Assert.Equal(["Breaking Bad", "The Office"], Picked(cut));
        Assert.DoesNotContain("Match your whole taste", cut.Markup);
    }

    [Fact]
    public void The_lean_in_the_address_is_asked_for_kept_within_bounds_and_shown_on_the_slider_from_the_first_show_to_the_second()
    {
        Service.Get(Blends, Of([]));

        var cut = Open($"{Both}&lean=70");
        Assert.Equal($"a={BreakingBad.Id}&b={TheOffice.Id}&lean=70", Assert.Single(Service.Queries(Blends)));
        // The slider's right is the second show, the lean is towards the first: 70 towards A sits at 30.
        Assert.Equal("30", cut.Find("input[type=range]").GetAttribute("value"));
        Assert.Contains("More Breaking Bad", cut.Find(".blend-lean").TextContent);
        Assert.Contains("More The Office", cut.Find(".blend-lean").TextContent);

        Address.NavigateTo($"{Both}&lean=95");
        cut.WaitForAssertion(() => Assert.Equal(2, Service.Queries(Blends).Count));
        Assert.EndsWith("&lean=80", Service.Queries(Blends)[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Moving_the_slider_puts_the_lean_in_the_address_and_blends_again_and_the_middle_takes_it_out()
    {
        Service.On(HttpMethod.Get, Blends, asked => Service.Json(Of([Match(Show(asked.Url.Query.EndsWith("lean=50", StringComparison.Ordinal) ? "Barry" : "Ozark"))])));
        var cut = Open(Both);
        Assert.Equal(["Barry"], Cards(cut));

        cut.Find("input[type=range]").Change("20");

        cut.WaitForAssertion(() => Assert.Equal(["Ozark"], Cards(cut)));
        Assert.EndsWith($"{Both}&lean=80", Address.Uri, StringComparison.Ordinal);
        Assert.EndsWith("&lean=80", Service.Queries(Blends)[^1], StringComparison.Ordinal);

        cut.Find("input[type=range]").Change("50");

        cut.WaitForAssertion(() => Assert.Equal(["Barry"], Cards(cut)));
        Assert.EndsWith(Both, Address.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void One_show_in_the_address_is_shown_picked_and_waits_for_the_other()
    {
        Knows(BreakingBad);

        var cut = Open($"blend?a={BreakingBad.Id}");

        Assert.Equal(["Breaking Bad"], Picked(cut));
        Assert.Equal("2008 · AMC", cut.Find(".show-picker-chosen .muted").TextContent);
        Assert.Equal("Second show", cut.Find("input[type=search]").GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll(".blend-examples"));
        Assert.Empty(Service.Queries(Blends));
    }

    [Fact]
    public void The_same_show_twice_is_one_pick_and_no_blend()
    {
        Knows(BreakingBad);

        var cut = Open($"blend?a={BreakingBad.Id}&b={BreakingBad.Id}");

        Assert.Equal(["Breaking Bad"], Picked(cut));
        Assert.Empty(Service.Queries(Blends));
    }

    [Fact]
    public void Typing_a_title_suggests_shows_other_than_the_one_already_picked_and_picking_one_blends_the_two()
    {
        Knows(BreakingBad);
        Suggests("the", TheOffice, BreakingBad, Show("The Wire", 2002));
        Service.Get(Blends, Of([Match(Show("Barry"))]));
        var cut = Open($"blend?a={BreakingBad.Id}");

        cut.Find("input[type=search]").Input(" the ");

        cut.WaitForElement("[role=option]", Typing);
        Assert.Equal("q=the", Assert.Single(Service.Queries(Suggest)));
        var options = cut.FindAll("[role=option]");
        Assert.Equal(["The Office", "The Wire"], options.Select(o => o.QuerySelector(".strong")!.TextContent));
        Assert.Contains("(2005)", options[0].TextContent);

        options[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Barry"], Cards(cut)));
        Assert.EndsWith(Both, Address.Uri, StringComparison.Ordinal);
        Assert.Equal(["Breaking Bad", "The Office"], Picked(cut));
        Assert.Empty(cut.FindAll("[role=option]"));
    }

    [Fact]
    public void A_title_the_catalog_doesnt_have_offers_a_search_for_it_and_one_letter_asks_nothing()
    {
        Suggests("mr robot");
        var cut = Open();
        var first = cut.Find("input[aria-label='First show']");

        first.Input("mr robot");

        cut.WaitForAssertion(() => Assert.Contains("No show in the catalog has that title.", cut.Markup), Typing);
        Assert.Equal("search?q=mr%20robot", cut.Find(".show-picker a").GetAttribute("href"));

        cut.Find("input[aria-label='First show']").Input("m");

        cut.WaitForAssertion(() => Assert.DoesNotContain("No show in the catalog has that title.", cut.Markup), Typing);
        Assert.Single(Service.Queries(Suggest));
    }

    [Fact]
    public void Changing_a_pick_takes_it_out_of_the_address_and_the_blend_away()
    {
        Service.Get(Blends, Of([Match(Show("Barry"))]));
        var cut = Open(Both);

        cut.FindAll(".show-picker-chosen button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["The Office"], Picked(cut)));
        Assert.EndsWith($"blend?b={TheOffice.Id}", Address.Uri, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".card-grid"));
        Assert.Empty(cut.FindAll("input[type=range]"));
        Assert.Equal("First show", cut.Find("input[type=search]").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_pair_to_try_is_found_by_its_exact_titles_and_blended()
    {
        // A longer title that holds the one asked for is not the show meant.
        Suggests("Breaking Bad", Show("Breaking Bad: The Movie"), BreakingBad);
        Suggests("The Office", TheOffice);
        Service.Get(Blends, Of([Match(Show("Barry"))]));
        var cut = Open();

        Button(cut, "Breaking Bad × The Office").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Barry"], Cards(cut)));
        Assert.EndsWith(Both, Address.Uri, StringComparison.Ordinal);
        Assert.Equal(["q=Breaking%20Bad", "q=The%20Office"], Service.Queries(Suggest));
    }

    [Fact]
    public void A_pair_with_a_show_the_catalog_doesnt_have_says_which_and_goes_nowhere()
    {
        Suggests("NCIS", Show("NCIS"));
        Suggests("Friends", Show("Friends from College"));
        var cut = Open();

        Button(cut, "NCIS × Friends").Click();

        Assert.StartsWith("Friends isn't in the catalog yet. Search for it to add it.", cut.WaitForElement("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.EndsWith("/blend", Address.Uri, StringComparison.Ordinal);
        Assert.Empty(Service.Queries(Blends));
    }

    [Fact]
    public void With_their_flags_on_it_points_to_a_mixtape_and_under_a_blend_to_a_taste_match()
    {
        FlagsOn.Add(FeatureFlags.Mixtape);
        FlagsOn.Add(FeatureFlags.TasteMatch);
        Service.Get(Blends, Of([Match(Show("Barry"))]));

        var cut = Open(Both);

        Assert.Equal("Make a mixtape", cut.WaitForElement("a[href=mixtape]").TextContent);
        Assert.Equal("Match your whole taste with a friend's", cut.WaitForElement($"a[href='{MyShows.MatchHref}']").TextContent);
    }

    [Fact]
    public void A_blend_that_cant_be_made_says_so_and_trying_again_makes_it()
    {
        Knows(BreakingBad);
        Knows(TheOffice);
        Service.Fails(HttpMethod.Get, Blends);
        var cut = Open(Both);
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".card-grid"));
        Assert.Equal(["Breaking Bad", "The Office"], Picked(cut));

        Service.Get(Blends, Of([Match(Show("Barry"))]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Barry"], Cards(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_refusal_for_blending_too_often_is_given_in_the_services_words()
    {
        Service.On(HttpMethod.Get, Blends, _ => StandInHttp.Json("""{"detail":"Slow down: 20 blends a minute."}""", HttpStatusCode.TooManyRequests));

        var cut = Open(Both);

        Assert.StartsWith("Slow down: 20 blends a minute.", cut.WaitForElement("[role=alert]").TextContent, StringComparison.Ordinal);
    }
}
