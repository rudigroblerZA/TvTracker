using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The landing page's universes, beyond the one line <see cref="WelcomeTests"/> reads of them on the page: the
/// biggest drawn as a galaxy that says in words what it shows, each a link, and the plan they need when they
/// need one.
/// </summary>
public class WelcomeUniversesTests : PageTests
{
    private static UniverseSummary Universe(string name, int shows) => new(Guid.NewGuid(), name, shows, shows * 5, 2012, null, []);

    private static readonly List<UniverseSummary> Seven =
    [
        Universe("Arrowverse", 9), Universe("One Chicago", 4), Universe("Star Trek", 3), Universe("The Walking Dead Universe Collection", 3),
        Universe("NCIS", 2), Universe("Law & Order", 2), Universe("Power", 2)
    ];

    private IRenderedComponent<WelcomeUniverses> Open(List<UniverseSummary> universes, bool plus = false) =>
        Render<WelcomeUniverses>(p => p.Add(u => u.Universes, universes).Add(u => u.Plus, plus));

    [Fact]
    public void It_counts_every_universe_and_the_shows_they_link_and_points_to_them()
    {
        var cut = Open(Seven);

        Assert.Equal("7 universes linking 25 shows.", Text(cut.Find(".lp-metric")));
        Assert.Equal("universes", cut.Find("a.lp-more").GetAttribute("href"));
    }

    [Fact]
    public void The_galaxy_says_in_words_which_universes_it_draws_the_five_biggest()
    {
        var cut = Open(Seven);

        Assert.Equal("The biggest universes: Arrowverse with 9 shows, One Chicago with 4 shows, Star Trek with 3 shows, The Walking Dead Universe Collection with 3 shows, NCIS with 2 shows",
            cut.Find("svg").GetAttribute("aria-label"));
        Assert.Equal(Seven.Take(5).Select(u => $"universes/{u.Id}"), cut.FindAll("svg a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Each_universe_drawn_is_named_in_full_for_a_pointer_and_cut_short_where_its_label_wouldnt_fit()
    {
        var cut = Open(Seven);

        Assert.Equal(["Arrowverse: 9 shows", "One Chicago: 4 shows", "Star Trek: 3 shows", "The Walking Dead Universe Collection: 3 shows", "NCIS: 2 shows"],
            Texts(cut, "svg a title"));
        Assert.Equal(["Arrowverse", "One Chicago", "Star Trek", "The Walking Dead Univ…", "NCIS"], Texts(cut, "svg a text"));
    }

    [Fact]
    public void A_universe_has_a_point_for_each_of_its_shows_up_to_eight()
    {
        var cut = Open([Universe("Arrowverse", 9), Universe("One Chicago", 4)]);

        Assert.Equal(8 + 4, cut.FindAll("circle:not(.lp-node-hub)").Count);
        Assert.Equal(2, cut.FindAll("circle.lp-node-hub").Count);
    }

    [Fact]
    public void Fewer_universes_than_the_galaxy_has_room_for_are_all_drawn()
    {
        var cut = Open(Seven[..2]);

        Assert.Equal("The biggest universes: Arrowverse with 9 shows, One Chicago with 4 shows", cut.Find("svg").GetAttribute("aria-label"));
        Assert.Equal(2, cut.FindAll("svg a").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_plan_universes_need_is_named_only_when_they_need_one(bool plus)
    {
        var cut = Open(Seven, plus);

        Assert.Equal(plus ? "Pro" : null, cut.FindAll(".lp-chip-plus").SingleOrDefault()?.TextContent);
    }
}
