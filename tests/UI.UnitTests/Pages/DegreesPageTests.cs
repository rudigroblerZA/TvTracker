using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Six degrees: the chain of actors between two picked shows, and the challenge that names two shows and how far
/// apart they are before it shows the chain.
/// </summary>
public class DegreesPageTests : PageTests
{
    private const string Chain = "catalog/api/v1/degrees";
    private const string Challenge = "catalog/api/v1/degrees/challenge";
    private const string Suggest = "catalog/api/v1/shows/suggest";

    private static readonly Guid Severance = Guid.NewGuid(), Parks = Guid.NewGuid(), Office = Guid.NewGuid(), Adam = Guid.NewGuid(), Rashida = Guid.NewGuid();

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static DegreesShow Show(Guid? id, string title, int? year = null) => new(id, title, null, year);

    private static DegreesResult TwoApart() => new(Show(Severance, "Severance", 2022), Show(Office, "The Office", 2005), 2,
        [
            new(Adam, "Adam Scott", null, Show(Severance, "Severance", 2022), "Mark Scout", Show(Parks, "Parks and Recreation", 2009), "Ben Wyatt"),
            new(Rashida, "Rashida Jones", null, Show(Parks, "Parks and Recreation", 2009), null, Show(Office, "The Office", 2005), "Karen Filippelli")
        ], 0);

    private static DegreesResult OneApart(DegreesShow to, int outside) =>
        new(Show(Severance, "Severance"), to, 1, [new(Adam, "Adam Scott", null, Show(Severance, "Severance"), null, to, null)], outside);

    /// <summary>
    /// The page with the catalog suggesting the same three shows whatever is typed.
    /// </summary>
    private IRenderedComponent<DegreesPage> Open()
    {
        Service.Get(Suggest, new ShowSummary[]
        {
            new(Severance, "Severance", null, 2022, ShowStatus.Airing, "Apple TV+", []),
            new(Office, "The Office", null, 2005, ShowStatus.Ended, "NBC", []),
            new(Parks, "Parks and Recreation", null, 2009, ShowStatus.Ended, "NBC", [])
        });
        return Render<DegreesPage>();
    }

    private static string[] Suggested(IRenderedComponent<DegreesPage> cut, string label) =>
        [.. cut.FindAll($"[aria-label='{label} suggestions'] [role=option] .strong").Select(o => o.TextContent)];

    private static void Type(IRenderedComponent<DegreesPage> cut, string label, string term)
    {
        cut.Find($"input[aria-label='{label}']").Input(term);
        // Suggestions come after a pause in typing.
        cut.WaitForAssertion(() => Assert.NotEmpty(Suggested(cut, label)), Patience);
    }

    private static void Pick(IRenderedComponent<DegreesPage> cut, string label, string title)
    {
        Type(cut, label, title);
        cut.FindAll($"[aria-label='{label} suggestions'] [role=option]").Single(o => o.TextContent.Contains(title, StringComparison.Ordinal)).Click();
    }

    private static void Press(IRenderedComponent<DegreesPage> cut, string button) => cut.FindAll("button").Single(b => b.TextContent == button).Click();

    private IRenderedComponent<DegreesPage> OpenWith(string first, string second)
    {
        var cut = Open();
        Pick(cut, "First show", first);
        Pick(cut, "Second show", second);
        return cut;
    }

    [Fact]
    public void Two_picked_shows_are_joined_by_the_chain_of_actors_between_them()
    {
        Service.Get(Chain, TwoApart());

        var cut = OpenWith("Severance", "The Office");

        cut.WaitForAssertion(() => Assert.Equal("2 degrees apart", cut.Find(".degrees h2").TextContent));
        Assert.Equal([$"from={Severance}&to={Office}"], Service.Queries(Chain));
        var steps = cut.FindAll(".degrees-chain a.strong");
        Assert.Equal(["Severance", "Adam Scott", "Parks and Recreation", "Rashida Jones", "The Office"], steps.Select(s => s.TextContent));
        Assert.Equal([$"shows/{Severance}", $"people/{Adam}", $"shows/{Parks}", $"people/{Rashida}", $"shows/{Office}"], steps.Select(s => s.GetAttribute("href")));
        // Who they played is said only when it's known in both shows.
        Assert.Equal(["Mark Scout in Severance · Ben Wyatt in Parks and Recreation", "In Parks and Recreation and The Office"],
            cut.FindAll(".degrees-link .small.muted").Select(p => p.TextContent));
        Assert.DoesNotContain("in the catalog yet", cut.Markup);
    }

    [Fact]
    public void One_actor_between_them_is_one_degree()
    {
        Service.Get(Chain, OneApart(Show(Office, "The Office"), outside: 0));

        var cut = OpenWith("Severance", "The Office");

        cut.WaitForAssertion(() => Assert.Equal("1 degree apart", cut.Find(".degrees h2").TextContent));
    }

    [Theory]
    [InlineData(1, "One show on the way isn't in the catalog yet; search for it to add it.")]
    [InlineData(3, "3 shows on the way aren't in the catalog yet; search for them to add them.")]
    public void A_show_on_the_way_thats_not_in_the_catalog_is_named_with_a_search_for_it(int outside, string said)
    {
        Service.Get(Chain, OneApart(Show(null, "Tell Me You Love Me & Other Lies", 2007), outside));

        var cut = OpenWith("Severance", "The Office");

        cut.WaitForElement(".degrees");
        var last = cut.FindAll(".degrees-show")[^1];
        Assert.Contains("Tell Me You Love Me & Other Lies · not in the catalog", last.TextContent);
        Assert.Equal(["search?q=Tell%20Me%20You%20Love%20Me%20%26%20Other%20Lies"], last.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
        Assert.Contains(cut.FindAll(".degrees p"), p => p.TextContent == said);
    }

    [Fact]
    public void Nothing_is_looked_for_until_both_shows_are_picked_and_the_second_cant_be_the_first()
    {
        var cut = Open();

        Pick(cut, "First show", "Severance");
        Type(cut, "Second show", "the");

        Assert.Equal(["The Office", "Parks and Recreation"], Suggested(cut, "Second show"));
        Assert.Empty(Service.Queries(Chain));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent == "Swap");
    }

    [Fact]
    public void Two_shows_with_no_chain_between_them_say_so()
    {
        var cut = OpenWith("Severance", "The Office");

        cut.WaitForAssertion(() => Assert.Contains("No chain of six or fewer actors joins these two", cut.Markup));
        Assert.Empty(cut.FindAll(".degrees"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_chain_that_cant_be_read_says_so()
    {
        Service.Fails(HttpMethod.Get, Chain);

        var cut = OpenWith("Severance", "The Office");

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".degrees"));
        Assert.DoesNotContain("No chain of six or fewer", cut.Markup);
    }

    [Fact]
    public void Swapping_asks_for_the_chain_the_other_way_round()
    {
        Service.Get(Chain, TwoApart());
        var cut = OpenWith("Severance", "The Office");
        cut.WaitForElement(".degrees");

        Press(cut, "Swap");

        cut.WaitForAssertion(() => Assert.Equal([$"from={Severance}&to={Office}", $"from={Office}&to={Severance}"], Service.Queries(Chain)));
        Assert.Equal(["The Office", "Severance"], cut.FindAll(".show-picker-chosen .strong").Select(s => s.TextContent));
    }

    [Fact]
    public void Changing_a_show_takes_the_chain_away_until_another_is_picked()
    {
        Service.Get(Chain, TwoApart());
        var cut = OpenWith("Severance", "The Office");
        cut.WaitForElement(".degrees");

        cut.FindAll(".show-picker-chosen button")[0].Click();

        Assert.Empty(cut.FindAll(".degrees"));
        Assert.Single(Service.Queries(Chain));

        Pick(cut, "First show", "Parks and Recreation");

        cut.WaitForElement(".degrees");
        Assert.Equal($"from={Parks}&to={Office}", Service.Queries(Chain)[^1]);
    }

    [Theory]
    [InlineData(1, "Severance to The Office: they connect in 1 step. Can you name the actors?")]
    [InlineData(2, "Severance to The Office: they connect in 2 steps. Can you name the actors?")]
    public void A_challenge_names_two_shows_and_how_far_apart_and_keeps_the_chain_until_asked(int degrees, string said)
    {
        Service.Get(Challenge, new DegreesChallenge(Show(Severance, "Severance"), Show(Office, "The Office"), degrees));
        Service.Get(Chain, TwoApart());
        var cut = Open();

        Press(cut, "Challenge me");

        cut.WaitForAssertion(() => Assert.Equal(said, cut.Find("section.panel p").TextContent.Trim()));
        Assert.Empty(Service.Queries(Chain));
        Assert.Empty(cut.FindAll(".degrees"));

        Press(cut, "Show me the chain");

        cut.WaitForElement(".degrees-chain");
        Assert.Equal([$"from={Severance}&to={Office}"], Service.Queries(Chain));
        Assert.DoesNotContain("Can you name the actors?", cut.Markup);
    }

    [Fact]
    public void Taking_a_challenge_clears_the_shows_picked_and_their_chain()
    {
        Service.Get(Chain, TwoApart());
        Service.Get(Challenge, new DegreesChallenge(Show(Parks, "Parks and Recreation"), Show(Office, "The Office"), 1));
        var cut = OpenWith("Severance", "The Office");
        cut.WaitForElement(".degrees");

        Press(cut, "Challenge me");

        cut.WaitForAssertion(() => Assert.Contains("Can you name the actors?", cut.Markup));
        Assert.Empty(cut.FindAll(".degrees"));
        Assert.Empty(cut.FindAll(".show-picker-chosen"));
        Assert.Equal(2, cut.FindAll(".show-picker input").Count);
    }

    [Fact]
    public void With_no_challenge_to_give_it_says_the_catalog_is_still_filling_up()
    {
        var cut = Open();

        Press(cut, "Challenge me");

        cut.WaitForAssertion(() => Assert.Equal("No challenge right now; the catalog is still filling up.", cut.Find("[role=alert] span").TextContent));
    }

    [Fact]
    public void A_challenge_that_cant_be_read_says_so()
    {
        Service.Fails(HttpMethod.Get, Challenge);
        var cut = Open();

        Press(cut, "Challenge me");

        cut.WaitForAssertion(() => Assert.Equal("Something went wrong on our side. Please try again.", cut.Find("[role=alert] span").TextContent));
        Assert.DoesNotContain("Can you name the actors?", cut.Markup);
    }

    [Fact]
    public void A_challenge_that_fails_doesnt_leave_the_one_before_on_the_page()
    {
        Service.Get(Challenge, new DegreesChallenge(Show(Severance, "Severance"), Show(Office, "The Office"), 2));
        var cut = Open();
        Press(cut, "Challenge me");
        cut.WaitForAssertion(() => Assert.Contains("Can you name the actors?", cut.Markup));

        Service.Fails(HttpMethod.Get, Challenge);
        Press(cut, "Challenge me");

        cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("Can you name the actors?", cut.Markup);
    }

    [Fact]
    public void A_title_that_only_matches_the_show_already_picked_says_so()
    {
        var cut = Open();
        Pick(cut, "First show", "Severance");
        Service.Get($"{Suggest}?q=sever", new ShowSummary[] { new(Severance, "Severance", null, 2022, ShowStatus.Airing, "Apple TV+", []) });

        cut.Find("input[aria-label='Second show']").Input("sever");

        cut.WaitForAssertion(() => Assert.Contains("You've already picked that one.", cut.Markup), Patience);
        Assert.Empty(cut.FindAll("[role=listbox]"));
    }
}
