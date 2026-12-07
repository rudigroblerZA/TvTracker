using System.Text.Json;
using System.Text.RegularExpressions;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// From the makers you love: who created the member's favourite shows, and what else those people have made that
/// the member hasn't seen. Analytics says what the member loves, the catalog who made it.
/// </summary>
public partial class MakersPageTests : PageTests
{
    private const string Loved = "analytics/api/v1/me/loved", Makers = "catalog/api/v1/makers/for-you";

    private static readonly Guid BreakingBad = Guid.NewGuid(), BetterCallSaul = Guid.NewGuid(), Fleabag = Guid.NewGuid(), Pluribus = Guid.NewGuid();

    private static readonly Guid Vince = Guid.NewGuid(), Peter = Guid.NewGuid(), Phoebe = Guid.NewGuid();

    private static readonly LovedShows Favourites = new([new LovedShow(BreakingBad, 1), new LovedShow(Fleabag, 0.5)], [BreakingBad, Fleabag, BetterCallSaul]);

    private static readonly YourMaker Gilligan = new(Vince, "Vince Gilligan", null, 2, [new ShowRef(BreakingBad, "Breaking Bad"), new ShowRef(BetterCallSaul, "Better Call Saul")], 2);

    private static readonly MakerCredit ByVince = new(Vince, "Vince Gilligan", new ShowRef(BreakingBad, "Breaking Bad"));

    private static readonly MakerCredit ByPeter = new(Peter, "Peter Gould", new ShowRef(BetterCallSaul, "Better Call Saul"));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(AngleSharp.Dom.IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    private static MadeShow Made(string title, Guid? showId = null, int? from = 2020, int? to = null, ShowStatus status = ShowStatus.Ended, double? rating = null, bool isNew = false) =>
        new(showId, $"tvmaze:{title}", title, null, from, to, status, rating, 0, isNew);

    private static MakerPick Pick(MadeShow show, params MakerCredit[] by) => new(show, by, 1);

    /// <summary>
    /// The page for a member with favourites, the catalog answering <paramref name="answer"/> about their makers.
    /// </summary>
    private IRenderedComponent<MakersPage> Open(MakersForYou answer)
    {
        Service.Get(Loved, Favourites);
        Service.On(HttpMethod.Post, Makers, _ => Service.Json(answer));
        return Open();
    }

    private IRenderedComponent<MakersPage> Open(bool signedIn = true)
    {
        if (signedIn)
        {
            SignIn();
        }
        var cut = Render<MakersPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Looking up who made your favourites…", cut.Markup));
        return cut;
    }

    [Fact]
    public void The_catalog_is_asked_about_the_shows_analytics_says_the_member_loves()
    {
        Open(new MakersForYou(2, 0, [], [], []));

        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Makers)));
        Assert.Equal([BreakingBad, Fleabag], sent.RootElement.GetProperty("loved").EnumerateArray().Select(l => l.GetProperty("showId").GetGuid()));
        Assert.Equal([BreakingBad, Fleabag, BetterCallSaul], sent.RootElement.GetProperty("known").EnumerateArray().Select(k => k.GetGuid()));
    }

    [Fact]
    public void A_member_with_no_favourites_is_told_how_to_get_some_and_the_catalog_isnt_asked()
    {
        Service.Get(Loved, new LovedShows([], [BetterCallSaul]));

        var cut = Open();

        Assert.Contains("Rate shows 4 or 5 stars, or follow them, and this finds the people who made them.", cut.Find(".notice").TextContent);
        Assert.Empty(cut.FindAll("section"));
        Assert.DoesNotContain($"POST {Makers}", Service.Calls);
    }

    [Fact]
    public void Each_maker_is_listed_with_the_favourites_they_made_and_how_much_else_there_is()
    {
        var cut = Open(new MakersForYou(3, 0,
            [Gilligan,
             new YourMaker(Phoebe, "Phoebe Waller-Bridge", null, 1, [new ShowRef(Fleabag, "Fleabag")], 0),
             new YourMaker(Peter, "Peter Gould", null, 1, [new ShowRef(BetterCallSaul, "Better Call Saul")], 3, Pending: true)],
            [], [Pick(Made("Pluribus", Pluribus), ByVince)]));

        var makers = cut.FindAll("[aria-labelledby=your-makers] li");
        Assert.Equal(["Vince Gilligan", "Phoebe Waller-Bridge", "Peter Gould"], makers.Select(m => m.QuerySelector("a.strong")!.TextContent));
        Assert.Equal(["Made Breaking Bad, Better Call Saul · 2 more you haven't seen", "Made Fleabag · nothing else you haven't seen",
            "Made Better Call Saul · their other shows aren't in yet"], makers.Select(m => Text(m.QuerySelector("div")!)));
        Assert.Equal([$"people/{Vince}", $"shows/{BreakingBad}", $"shows/{BetterCallSaul}"], makers[0].QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
        Assert.Empty(cut.FindAll(".notice"));
    }

    [Fact]
    public void Makers_still_being_looked_up_are_counted()
    {
        var cut = Open(new MakersForYou(3, 2, [Gilligan], [], [Pick(Made("Pluribus", Pluribus), ByVince)]));

        Assert.Equal("Still looking up what 2 of these makers have made. More will turn up as they're found.", cut.Find(".notice").TextContent);
    }

    [Fact]
    public void Favourites_with_no_credited_maker_say_so()
    {
        var cut = Open(new MakersForYou(3, 0, [], [], []));

        Assert.Contains("TVmaze credits no creator or developer on your 3 favourite shows yet.", cut.Markup);
        Assert.Empty(cut.FindAll("section"));
        // There are no makers to have seen everything of.
        Assert.DoesNotContain("You've seen everything", cut.Markup);
    }

    [Fact]
    public void New_shows_and_unseen_ones_are_listed_apart_each_with_who_made_it_and_why_they_count()
    {
        var cut = Open(new MakersForYou(2, 0, [Gilligan],
            [Pick(Made("Pluribus", Pluribus, from: 2025, status: ShowStatus.Airing, rating: 8.14, isNew: true), ByVince),
             Pick(Made("Wycaro", from: 2027, status: ShowStatus.Upcoming), ByVince),
             Pick(Made("Untitled Gould Project", from: null, status: ShowStatus.Upcoming), ByPeter)],
            [Pick(Made("The X-Files", from: 1993, to: 2018, rating: 8.6), ByVince, ByPeter)]));

        var coming = cut.FindAll("[aria-labelledby=makers-new] li");
        Assert.Equal(["Pluribus", "Wycaro", "Untitled Gould Project"], coming.Select(c => c.QuerySelector("a.strong")!.TextContent));
        Assert.Equal(["2025– · ★ 8.1 New", "2027 Coming", "year unknown In development"], coming.Select(c => Text(c.QuerySelector(".muted.small")!)));
        Assert.Equal("By Vince Gilligan (Breaking Bad)", Text(coming[0].QuerySelector(".small:not(.muted):not(.poster)")!));

        var unseen = Assert.Single(cut.FindAll("[aria-labelledby=makers-picks] li"));
        Assert.Equal("1993–2018 · ★ 8.6", Text(unseen.QuerySelector(".muted.small")!));
        Assert.Equal("By Vince Gilligan (Breaking Bad), Peter Gould (Better Call Saul)", Text(unseen.QuerySelector(".small:not(.muted):not(.poster)")!));
        Assert.Equal([$"people/{Vince}", $"people/{Peter}"], unseen.QuerySelectorAll(".small:not(.muted):not(.poster) a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_show_in_the_catalog_links_to_its_page_and_one_that_isnt_to_a_search_for_it()
    {
        var cut = Open(new MakersForYou(2, 0, [Gilligan], [], [Pick(Made("Pluribus", Pluribus), ByVince), Pick(Made("The Lone Gunmen & Co"), ByVince)]));

        var titles = cut.FindAll("[aria-labelledby=makers-picks] a.strong");
        Assert.Equal([$"shows/{Pluribus}", "search?q=The%20Lone%20Gunmen%20%26%20Co"], titles.Select(t => t.GetAttribute("href")));
        Assert.Null(titles[0].GetAttribute("title"));
        Assert.Equal("Not in the catalog yet; search imports it", titles[1].GetAttribute("title"));
        Assert.Empty(cut.FindAll("#makers-new"));
    }

    [Fact]
    public void A_member_who_has_seen_all_their_makers_made_is_told_so()
    {
        var cut = Open(new MakersForYou(2, 0, [Gilligan with { OtherShows = 0 }], [], []));

        Assert.Contains("You've seen everything your makers have made, as far as TVmaze knows.", cut.Markup);
        Assert.Empty(cut.FindAll("#makers-new, #makers-picks"));
    }

    [Fact]
    public void Only_new_shows_dont_say_the_member_has_seen_everything()
    {
        var cut = Open(new MakersForYou(2, 0, [Gilligan], [Pick(Made("Pluribus", Pluribus, isNew: true), ByVince)], []));

        Assert.NotEmpty(cut.FindAll("#makers-new"));
        Assert.Empty(cut.FindAll("#makers-picks"));
        Assert.DoesNotContain("You've seen everything", cut.Markup);
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in()
    {
        var cut = Open(signedIn: false);

        Assert.Contains("Sign in to see what the makers of your favourite shows have made.", cut.Markup);
        Assert.Empty(cut.FindAll(".notice"));
    }

    [Fact]
    public void Favourites_that_cant_be_read_say_so()
    {
        Service.Fails(HttpMethod.Get, Loved);

        var cut = Open();

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".notice"));
        Assert.DoesNotContain($"POST {Makers}", Service.Calls);
    }

    [Fact]
    public void Makers_that_cant_be_read_say_so_and_can_be_asked_for_again()
    {
        Service.Get(Loved, Favourites);
        Service.Fails(HttpMethod.Post, Makers);
        var cut = Open();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section"));

        Service.On(HttpMethod.Post, Makers, _ => Service.Json(new MakersForYou(2, 0, [Gilligan], [], [Pick(Made("Pluribus", Pluribus), ByVince)])));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Vince Gilligan", cut.Find("[aria-labelledby=your-makers] a.strong").TextContent));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }
}
