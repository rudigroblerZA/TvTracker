using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Mixtape: three to five shows picked by title, slot by slot, and the shows that fit all of them; the picks are
/// held in the address, so a mixtape can be shared.
/// </summary>
public class MixtapePageTests : PageTests
{
    private const string Mixtapes = "catalog/api/v1/shows/mixtape";

    private const string Suggest = "catalog/api/v1/shows/suggest";

    private const string Follows = "tracking/api/v1/follows";

    // The picker waits for a pause in typing before it asks, so its suggestions are waited for with room to spare.
    private static readonly TimeSpan Typing = TimeSpan.FromSeconds(10);

    private static readonly ShowSummary BreakingBad = Show("Breaking Bad", 2008, "AMC");

    private static readonly ShowSummary Ozark = Show("Ozark", 2017, "Netflix");

    private static readonly ShowSummary Saul = Show("Better Call Saul", 2015, "AMC");

    private static readonly ShowSummary TheWire = Show("The Wire", 2002, "HBO");

    private static readonly ShowSummary Fargo = Show("Fargo", 2014, "FX");

    private static ShowSummary Show(string title, int? year = null, string? network = null) => new(Guid.NewGuid(), title, null, year, ShowStatus.Ended, network, []);

    private static string Ids(params ShowSummary[] shows) => string.Join(',', shows.Select(s => s.Id));

    private static MixtapeLink Link(ShowSummary to, int closeness, params string[] genres) => new(to.Id, closeness, genres);

    private static MixtapeMatch Match(ShowSummary show, params MixtapeLink[] links) => new(show, 80, links);

    /// <summary>
    /// A match as near to each of the three as to the others, sharing nothing but what they all do.
    /// </summary>
    private static MixtapeMatch Plain(string title) => Match(Show(title), Link(BreakingBad, 80), Link(Ozark, 70), Link(Saul, 60));

    private static Mixtape Of(IReadOnlyList<ShowSummary> shows, IReadOnlyList<MixtapeMatch> matches, string[]? shared = null, bool indexed = true, bool loose = false) =>
        new(shows, indexed, shared ?? [], matches, loose);

    private static Mixtape OfThree(params MixtapeMatch[] matches) => Of([BreakingBad, Ozark, Saul], matches);

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The ids the address holds, as the page put them there.
    /// </summary>
    private string Held => Uri.UnescapeDataString(new Uri(Address.Uri).Query);

    /// <summary>
    /// What the catalog knows of a show by its id, which the page asks when the mixtape doesn't bring its shows.
    /// </summary>
    private void Knows(ShowSummary show) => Service.Get($"catalog/api/v1/shows/{show.Id}", new ShowDetail(show.Id, show.Title, null, null, null,
        show.Year is { } year ? new DateOnly(year, 1, 20) : null, show.Status, show.Network, show.Genres, [], [], "US", [], null, null, null));

    private void Suggests(string term, params ShowSummary[] shows) => Service.Get($"{Suggest}?q={Uri.EscapeDataString(term)}", shows);

    /// <summary>
    /// The page with <paramref name="ids"/> in its address, once whatever they name is in.
    /// </summary>
    private IRenderedComponent<MixtapePage> Open(string? ids = null)
    {
        Address.NavigateTo(ids is null ? "mixtape" : $"mixtape?ids={ids}");
        var cut = Render<MixtapePage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Mixing…", cut.Markup));
        return cut;
    }

    private static List<string> Picked(IRenderedComponent<MixtapePage> cut) => [.. cut.FindAll(".show-picker-chosen .strong").Select(t => t.TextContent)];

    private static List<string> Cards(IRenderedComponent<MixtapePage> cut) => [.. cut.FindAll(".show-card-title").Select(t => t.TextContent)];

    /// <summary>
    /// The slots still to fill, each as its name and whether it can be typed in yet.
    /// </summary>
    private static List<string> ToFill(IRenderedComponent<MixtapePage> cut) =>
        [.. cut.FindAll(".mixtape-slot input[type=search]").Select(i => $"{i.GetAttribute("aria-label")}{(i.HasAttribute("disabled") ? ", waiting" : "")}")];

    private static IElement? Button(IRenderedComponent<MixtapePage> cut, string text) => cut.FindAll("button").SingleOrDefault(b => b.TextContent.Trim() == text);

    [Fact]
    public void With_nothing_picked_there_are_three_slots_filled_in_order_and_mixes_to_try()
    {
        var cut = Open();

        Assert.Equal(["Show 1", "Show 2, waiting", "Show 3, waiting"], ToFill(cut));
        Assert.Equal("Pick show 2 first", cut.FindAll(".mixtape-slot input")[2].GetAttribute("placeholder"));
        Assert.Equal(["The Office + Superstore + Abbott Elementary", "Breaking Bad + Ozark + Better Call Saul", "Stranger Things + Severance + Black Mirror"],
            cut.FindAll(".blend-examples button").Select(b => b.TextContent));
        Assert.Null(Button(cut, "+ Add another show"));
        Assert.DoesNotContain(Service.Calls, c => c == $"GET {Mixtapes}");
    }

    [Fact]
    public void Three_shows_in_the_address_are_mixed_and_each_match_says_which_it_is_closest_to_and_what_more_it_takes_from_which()
    {
        var barry = Show("Barry", 2018, "HBO");
        Service.Get(Mixtapes, Of([BreakingBad, Ozark, Saul],
        [
            Match(barry, Link(BreakingBad, 80, "Crime", "Thriller"), Link(Ozark, 90, "Crime"), Link(Saul, 70, "Drama", "Legal")),
            Match(Show("Narcos"), Link(BreakingBad, 85, "Drama"), Link(Ozark, 60), Link(Saul, 60))
        ], shared: ["Crime", "Drama"]));

        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        Assert.Equal($"ids={Ids(BreakingBad, Ozark, Saul)}", Assert.Single(Service.Queries(Mixtapes)));
        Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul"], Picked(cut));
        Assert.Empty(cut.FindAll(".blend-examples"));
        Assert.Equal("What they have in common: Crime, Drama", cut.Find(".mixtape-pickers ~ p.small").TextContent);
        var cards = cut.FindAll("a.show-card");
        Assert.Equal(["Barry", "Narcos"], Cards(cut));
        // The link says where the show was found, so a follow from there counts as the mixtape's.
        Assert.Equal($"shows/{barry.Id}?from=mixtape", cards[0].GetAttribute("href"));
        // A genre they all share is said once above, not again as a reason.
        Assert.Equal(["2018 · HBO", "Closest to Ozark · Thriller like Breaking Bad · Legal like Better Call Saul"], cards[0].QuerySelectorAll(".muted.small").Select(l => l.TextContent));
        Assert.Equal("Breaking Bad 80% · Ozark 90% · Better Call Saul 70%", cards[0].QuerySelector(".mixtape-bar")!.GetAttribute("title"));
        Assert.Equal(["Closest to Breaking Bad"], cards[1].QuerySelectorAll(".muted.small").Select(l => l.TextContent));
        // A visitor follows nothing, and nothing is asked about what they follow.
        Assert.DoesNotContain(Service.Calls, c => c == $"GET {Follows}");
        Assert.DoesNotContain("On your list", cut.Markup);
    }

    [Fact]
    public void A_member_is_told_which_matches_are_already_on_their_list()
    {
        SignIn();
        var barry = Show("Barry");
        Service.Get(Follows, new[] { new Follow(barry.Id, "Barry", null, ShowStatus.Ended, WatchStatus.PlanToWatch, 0, 32, DateTime.UtcNow) });
        Service.Get(Mixtapes, OfThree(Plain("Narcos"), Match(barry, Link(BreakingBad, 80), Link(Ozark, 70), Link(Saul, 60))));

        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        var cards = cut.FindAll("a.show-card");
        Assert.DoesNotContain("On your list", cards[0].TextContent);
        Assert.Contains("On your list", cards[1].TextContent);
    }

    [Fact]
    public void Shows_with_little_in_common_are_mixed_with_a_word_that_the_matches_are_loose_and_no_line_of_what_they_share()
    {
        Service.Get(Mixtapes, Of([BreakingBad, Ozark, Saul], [Plain("Narcos")], loose: true));

        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        Assert.Contains("These shows don't have much in common", cut.Find(".notice").TextContent);
        Assert.Equal(["Narcos"], Cards(cut));
        Assert.DoesNotContain("What they have in common", cut.Markup);
    }

    [Fact]
    public void A_show_not_yet_indexed_says_to_try_again_and_shows_no_matches()
    {
        Service.Get(Mixtapes, Of([BreakingBad, Ozark, Saul], [], indexed: false));

        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        Assert.Contains("still being indexed", cut.Find(".notice").TextContent);
        Assert.Empty(cut.FindAll(".card-grid"));
        Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul"], Picked(cut));
    }

    [Fact]
    public void Two_shows_in_the_address_are_shown_picked_and_wait_for_a_third()
    {
        Knows(BreakingBad);
        Knows(Ozark);

        var cut = Open(Ids(BreakingBad, Ozark));

        Assert.Equal(["Breaking Bad", "Ozark"], Picked(cut));
        Assert.Equal(["Show 3"], ToFill(cut));
        Assert.Empty(cut.FindAll(".blend-examples"));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.DoesNotContain(Service.Calls, c => c == $"GET {Mixtapes}");
    }

    [Fact]
    public void Ids_that_arent_ids_or_come_twice_are_passed_over_and_no_more_than_five_are_mixed()
    {
        var sixth = Show("Narcos");
        Service.Get(Mixtapes, Of([BreakingBad, Ozark, Saul, TheWire, Fargo], [Plain("Barry")]));

        var cut = Open($"{BreakingBad.Id},nonsense,{Ids(BreakingBad, Ozark, Saul, TheWire, Fargo, sixth)},");

        Assert.Equal($"ids={Ids(BreakingBad, Ozark, Saul, TheWire, Fargo)}", Assert.Single(Service.Queries(Mixtapes)));
        Assert.Equal(5, Picked(cut).Count);
        Assert.Empty(ToFill(cut));
        Assert.Null(Button(cut, "+ Add another show"));
    }

    [Theory]
    [InlineData(1, "One show in this mixtape isn't in the catalog any more. Pick another to mix.")]
    [InlineData(2, "2 shows in this mixtape aren't in the catalog any more. Pick others to mix.")]
    public void Shows_that_have_left_the_catalog_are_counted_and_the_rest_stay_picked(int gone, string said)
    {
        // A mixtape with a show the catalog no longer has is a 404, as is the show itself.
        ShowSummary[] all = [BreakingBad, Ozark, Saul];
        foreach (var show in all[..^gone])
        {
            Knows(show);
        }

        var cut = Open(Ids(all));

        Assert.Equal(said, cut.Find(".notice").TextContent);
        Assert.Equal(all[..^gone].Select(s => s.Title), Picked(cut));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Empty(cut.FindAll(".card-grid"));
    }

    [Fact]
    public void Three_known_shows_with_no_mixtape_say_it_couldnt_be_made_and_trying_again_makes_it()
    {
        Knows(BreakingBad);
        Knows(Ozark);
        Knows(Saul);
        var cut = Open(Ids(BreakingBad, Ozark, Saul));
        var alert = cut.WaitForElement("[role=alert]");
        Assert.StartsWith("Couldn't mix these shows right now.", alert.TextContent, StringComparison.Ordinal);
        Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul"], Picked(cut));
        Assert.Empty(cut.FindAll(".notice"));

        Service.Get(Mixtapes, OfThree(Plain("Narcos")));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Narcos"], Cards(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Typing_in_the_next_slot_suggests_shows_not_yet_picked_and_picking_the_third_mixes_them()
    {
        Knows(BreakingBad);
        Knows(Ozark);
        Suggests("al", Ozark, Saul, Show("Alias", 2001));
        Service.Get(Mixtapes, OfThree(Plain("Narcos")));
        var cut = Open(Ids(BreakingBad, Ozark));

        cut.Find("input[aria-label='Show 3']").Input("al");

        cut.WaitForElement("[role=option]", Typing);
        Assert.Equal("q=al", Assert.Single(Service.Queries(Suggest)));
        var options = cut.FindAll("[role=option]");
        Assert.Equal(["Better Call Saul", "Alias"], options.Select(o => o.QuerySelector(".strong")!.TextContent));

        options[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Narcos"], Cards(cut)));
        Assert.Equal($"?ids={Ids(BreakingBad, Ozark, Saul)}", Held);
        Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul"], Picked(cut));
    }

    [Fact]
    public void A_fourth_slot_is_added_on_asking_and_a_show_picked_in_it_joins_the_mix()
    {
        Suggests("wire", TheWire);
        Service.On(HttpMethod.Get, Mixtapes, asked => Service.Json(asked.Url.Query.Contains(TheWire.Id.ToString(), StringComparison.Ordinal)
            ? Of([BreakingBad, Ozark, Saul, TheWire], [Plain("Barry")])
            : OfThree(Plain("Narcos"))));
        var cut = Open(Ids(BreakingBad, Ozark, Saul));
        Assert.Empty(ToFill(cut));

        Button(cut, "+ Add another show")!.Click();

        Assert.Equal(["Show 4"], ToFill(cut));
        Assert.Null(Button(cut, "+ Add another show"));
        // The three already picked are still mixed while the fourth is chosen.
        Assert.Equal(["Narcos"], Cards(cut));

        cut.Find("input[aria-label='Show 4']").Input("wire");
        cut.WaitForElement("[role=option]", Typing).Click();

        cut.WaitForAssertion(() => Assert.Equal(["Barry"], Cards(cut)));
        Assert.Equal($"?ids={Ids(BreakingBad, Ozark, Saul, TheWire)}", Held);
        Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul", "The Wire"], Picked(cut));
        Assert.NotNull(Button(cut, "+ Add another show"));
    }

    [Fact]
    public void Changing_a_pick_takes_it_out_and_the_others_move_up_with_the_last_slot_free()
    {
        Service.Get(Mixtapes, OfThree(Plain("Narcos")));
        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        cut.FindAll(".show-picker-chosen button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Ozark", "Better Call Saul"], Picked(cut)));
        Assert.Equal($"?ids={Ids(Ozark, Saul)}", Held);
        Assert.Equal(["Show 3"], ToFill(cut));
        Assert.Empty(cut.FindAll(".card-grid"));
        Assert.Single(Service.Queries(Mixtapes));
    }

    [Fact]
    public void A_mix_to_try_is_found_by_its_exact_titles_and_mixed()
    {
        // A longer title that holds the one asked for is not the show meant.
        Suggests("Breaking Bad", Show("Breaking Bad: The Movie"), BreakingBad);
        Suggests("Ozark", Ozark);
        Suggests("Better Call Saul", Saul);
        Service.Get(Mixtapes, OfThree(Plain("Narcos")));
        var cut = Open();

        Button(cut, "Breaking Bad + Ozark + Better Call Saul")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Narcos"], Cards(cut)));
        Assert.Equal($"?ids={Ids(BreakingBad, Ozark, Saul)}", Held);
        Assert.Equal(["q=Breaking%20Bad", "q=Ozark", "q=Better%20Call%20Saul"], Service.Queries(Suggest));
    }

    [Fact]
    public void A_mix_to_try_with_a_show_the_catalog_doesnt_have_says_which_and_goes_nowhere()
    {
        Suggests("Breaking Bad", BreakingBad);
        Suggests("Ozark", Show("Ozark: The Aftershow"));
        var cut = Open();

        Button(cut, "Breaking Bad + Ozark + Better Call Saul")!.Click();

        Assert.StartsWith("Ozark isn't in the catalog yet. Search for it to add it.", cut.WaitForElement("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Equal("", Held);
        Assert.Empty(Picked(cut));
    }

    [Fact]
    public void A_mix_to_try_that_cant_be_looked_up_says_so_and_trying_again_looks_it_up_again()
    {
        Service.Fails(HttpMethod.Get, Suggest);
        var cut = Open();
        Button(cut, "Breaking Bad + Ozark + Better Call Saul")!.Click();
        var alert = cut.WaitForElement("[role=alert]");

        Suggests("Breaking Bad", BreakingBad);
        Suggests("Ozark", Ozark);
        Suggests("Better Call Saul", Saul);
        Service.Get(Mixtapes, OfThree(Plain("Narcos")));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Narcos"], Cards(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_mixtape_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Mixtapes);
        var cut = Open(Ids(BreakingBad, Ozark, Saul));
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".card-grid"));

        Service.Get(Mixtapes, OfThree(Plain("Narcos")));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Narcos"], Cards(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul"], Picked(cut));
    }

    [Fact]
    public void A_refusal_for_mixing_too_often_is_given_in_the_services_words()
    {
        Service.On(HttpMethod.Get, Mixtapes, _ => StandInHttp.Json("""{"detail":"Slow down: 20 mixtapes a minute."}""", HttpStatusCode.TooManyRequests));

        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        Assert.StartsWith("Slow down: 20 mixtapes a minute.", cut.WaitForElement("[role=alert]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shared_mixtape_that_fails_keeps_its_shows_picked_beside_the_error()
    {
        Service.Fails(HttpMethod.Get, Mixtapes);
        Knows(BreakingBad);
        Knows(Ozark);
        Knows(Saul);

        var cut = Open(Ids(BreakingBad, Ozark, Saul));

        cut.WaitForElement("[role=alert]");
        cut.WaitForAssertion(() => Assert.Equal(["Breaking Bad", "Ozark", "Better Call Saul"], Picked(cut)));
    }
}
