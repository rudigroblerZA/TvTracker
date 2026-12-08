using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's link to its shared universe on its page: the shows it shares characters with, how each relates to it
/// and which characters. It is an extra: nothing shows for a show in no universe, or when it can't be read.
/// </summary>
public class UniverseSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Flash = Guid.NewGuid(), Legends = Guid.NewGuid(), Supergirl = Guid.NewGuid();

    private static readonly string Path = $"catalog/api/v1/shows/{Show}/universe";

    private static UniverseShow In(Guid id, string title, int? year = 2014) => new(new ShowSummary(id, title, null, year, ShowStatus.Ended, null, []), 0);

    private static UniverseLink Link(Guid a, Guid b, string kind, params string[] characters) =>
        new(a, b, kind, [.. characters.Select(c => new SharedCharacter(Guid.NewGuid(), "Someone", null, c))]);

    private static Universe Arrowverse(IReadOnlyList<UniverseShow> others, params UniverseLink[] links) =>
        new(Guid.NewGuid(), "Arrowverse", [In(Show, "Arrow", 2012), .. others], links);

    private IRenderedComponent<UniverseSection> Open()
    {
        var cut = Render<UniverseSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private IRenderedComponent<UniverseSection> Open(Universe universe)
    {
        Service.Get(Path, universe);
        var cut = Open();
        cut.WaitForElement("h2");
        return cut;
    }

    [Fact]
    public void A_show_in_no_universe_has_no_section()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void A_universe_that_cant_be_read_leaves_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void A_universe_in_which_the_show_links_to_nothing_itself_has_no_section()
    {
        Service.Get(Path, Arrowverse([In(Flash, "The Flash"), In(Legends, "Legends of Tomorrow")], Link(Flash, Legends, "crossover", "Barry Allen")));

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void It_names_the_universe_with_how_many_shows_it_has_and_links_to_it()
    {
        var cut = Open(Arrowverse([In(Flash, "The Flash")], Link(Show, Flash, "crossover", "Barry Allen")));

        Assert.Equal("Shared universe", cut.Find("h2").TextContent);
        Assert.Equal("Part of the Arrowverse universe: 2 shows. See how they fit on its timeline.", Text(cut.Find("h2 + p")));
        Assert.Equal($"universes/{Show}", cut.Find("h2 + p a").GetAttribute("href"));
        // Every show of the universe is already here.
        Assert.DoesNotContain("See the whole universe", cut.Markup);
    }

    [Fact]
    public void The_shows_it_links_to_are_listed_the_one_sharing_most_characters_first_with_up_to_three_named()
    {
        var cut = Open(Arrowverse([In(Flash, "The Flash"), In(Legends, "Legends of Tomorrow", null)],
            Link(Show, Legends, "franchise"),
            Link(Show, Flash, "crossover", "Barry Allen", "Oliver Queen", "Felicity Smoak", "John Diggle", "Cisco Ramon")));

        Assert.Equal(
        [
            "The Flash · crossover (2014) Barry Allen, Oliver Queen, Felicity Smoak and 2 more",
            "Legends of Tomorrow · same franchise Shares its franchise name and makers"
        ], cut.FindAll(".universe-links li").Select(Words));
        Assert.Equal([$"shows/{Flash}", $"shows/{Legends}"], cut.FindAll(".universe-links a").Select(a => a.GetAttribute("href")));
    }

    [Theory]
    [InlineData("revival", true, "revival (2014)")]
    [InlineData("revival", false, "the original (2014)")]
    [InlineData("continuation", true, "continues the story (2014)")]
    [InlineData("continuation", false, "where it started (2014)")]
    [InlineData("franchise", true, "same franchise (2014)")]
    [InlineData("crossover", false, "crossover (2014)")]
    public void How_the_other_show_relates_is_said_from_this_shows_side(string kind, bool otherIsLater, string label)
    {
        var cut = Open(Arrowverse([In(Flash, "The Flash")], otherIsLater ? Link(Show, Flash, kind, "Barry Allen") : Link(Flash, Show, kind, "Barry Allen")));

        Assert.Equal($"The Flash · {label} Barry Allen", Words(cut.Find(".universe-links li")));
    }

    [Fact]
    public void Three_shared_characters_are_all_named()
    {
        var cut = Open(Arrowverse([In(Flash, "The Flash")], Link(Show, Flash, "crossover", "Barry Allen", "Oliver Queen", "Felicity Smoak")));

        Assert.EndsWith("Barry Allen, Oliver Queen, Felicity Smoak", Words(cut.Find(".universe-links li")), StringComparison.Ordinal);
    }

    [Fact]
    public void No_more_than_four_are_listed_and_the_rest_wait_in_the_whole_universe()
    {
        Guid[] ids = [.. Enumerable.Range(0, 5).Select(_ => Guid.NewGuid())];

        var cut = Open(Arrowverse([.. ids.Select((id, i) => In(id, $"Spin-off {i + 1}"))],
            [.. ids.Select((id, i) => Link(Show, id, "crossover", [.. Enumerable.Range(0, 5 - i).Select(c => $"Character {c}")]))]));

        Assert.Equal(["Spin-off 1", "Spin-off 2", "Spin-off 3", "Spin-off 4"], Texts(cut, ".universe-links a.strong"));
        var all = cut.Find("section > a.small");
        Assert.Equal(("See the whole universe", $"universes/{Show}"), (all.TextContent, all.GetAttribute("href")));
    }

    [Fact]
    public void A_universe_with_shows_this_one_doesnt_link_to_itself_offers_the_whole_of_it()
    {
        var cut = Open(Arrowverse([In(Flash, "The Flash"), In(Supergirl, "Supergirl")],
            Link(Show, Flash, "crossover", "Barry Allen"), Link(Flash, Supergirl, "crossover", "Kara Danvers")));

        Assert.Equal(["The Flash"], Texts(cut, ".universe-links a.strong"));
        Assert.Contains("3 shows.", Text(cut.Find("h2 + p")));
        Assert.Equal("See the whole universe", cut.Find("section > a.small").TextContent);
    }

    [Fact]
    public void Another_show_gets_its_own_universe()
    {
        var cut = Open(Arrowverse([In(Flash, "The Flash")], Link(Show, Flash, "crossover", "Barry Allen")));
        var other = Guid.NewGuid();

        cut.Render(p => p.Add(s => s.ShowId, other));

        cut.WaitForAssertion(() => Assert.Contains($"GET catalog/api/v1/shows/{other}/universe", Service.Calls));
        cut.WaitForAssertion(() => Assert.Empty(cut.Markup.Trim()));
    }
}
