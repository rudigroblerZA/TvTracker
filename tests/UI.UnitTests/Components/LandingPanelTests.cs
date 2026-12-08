using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Whether an ended show sticks the landing: the verdict, the finale against the show's other episodes, and the
/// final season against the others, said without naming the finale.
/// </summary>
public class LandingPanelTests : PageTests
{
    /// <summary>
    /// A landing as it is stored now, with the counts behind the shares and ranks.
    /// </summary>
    private static Landing Counted(string verdict = "sticks", int higher = 0, int lower = 60, int others = 60, int seasons = 0, int seasonsHigher = 0, int seasonsLower = 0) =>
        new(verdict, 9.1, 8.2, 0.9, null, 0, higher, lower, others, seasons, seasonsHigher, seasonsLower);

    private string Said(Landing landing)
    {
        var cut = Render<LandingPanel>(p => p.Add(l => l.Landing, landing));
        return Text(cut.Find("h3 + p"));
    }

    [Fact]
    public void A_show_that_hasnt_ended_has_no_panel()
    {
        var cut = Render<LandingPanel>(p => p.Add(l => l.Landing, null));

        Assert.Empty(cut.Markup.Trim());
    }

    [Theory]
    [InlineData("sticks", "Sticks the landing")]
    [InlineData("great-finale", "Great finale, weaker last season")]
    [InlineData("finale-lets-down", "The finale lets it down")]
    [InlineData("fizzles", "Fizzles out")]
    [InlineData("weaker-last-season", "Weaker last season")]
    [InlineData("as-it-ran", "Ends as it ran")]
    public void The_verdict_is_put_in_words_under_the_question(string verdict, string headline)
    {
        var cut = Render<LandingPanel>(p => p.Add(l => l.Landing, Counted(verdict)));

        Assert.Equal("Does it stick the landing?", cut.Find("h3").TextContent);
        Assert.Equal(headline, cut.Find(".tag").TextContent);
        Assert.Contains($"landing-{verdict}", cut.Find(".tag").ClassList);
        Assert.Equal("Spoiler-free: from TVmaze's ratings of the last episode and season against the rest.", Text(cut.Find("p.muted")));
    }

    [Theory]
    [InlineData("as-it-ran")]
    [InlineData("weaker-last-season")]
    public void A_finale_like_any_other_episode_is_said_to_be_close_to_the_typical_one(string verdict)
    {
        Assert.EndsWith(" The finale rates 9.1, close to its typical episode (8.2).", Said(Counted(verdict)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 60, 60, "higher than any other episode")]
    [InlineData(60, 0, 60, "lower than any other episode")]
    [InlineData(6, 54, 60, "above 90% of its episodes")]
    [InlineData(45, 15, 60, "below 75% of its episodes")]
    // Tied with some: it didn't beat every one, and a share is never rounded up to all or down to none.
    [InlineData(0, 298, 299, "above 99% of its episodes")]
    [InlineData(0, 1, 250, "above 1% of its episodes")]
    [InlineData(249, 0, 250, "below 99% of its episodes")]
    public void The_finale_is_set_against_the_other_episodes_by_how_many_it_beats(int higher, int lower, int others, string against)
    {
        Assert.Equal($"Sticks the landing The finale rates 9.1, {against} (typical: 8.2).", Said(Counted(higher: higher, lower: lower, others: others)));
    }

    [Theory]
    [InlineData(0.9, "above 90% of its episodes")]
    [InlineData(0.5, "above 50% of its episodes")]
    [InlineData(0.2, "below 80% of its episodes")]
    public void A_landing_stored_before_the_counts_goes_by_the_share_of_episodes_the_finale_beats(double beats, string against)
    {
        Assert.Equal($"Sticks the landing The finale rates 9.1, {against} (typical: 8.2).", Said(new Landing("sticks", 9.1, 8.2, beats, null, 0)));
    }

    [Theory]
    [InlineData(1, 6, "the final season is its best")]
    [InlineData(6, 6, "the final season is its weakest")]
    [InlineData(2, 6, "the final season is its 2nd best of 6")]
    public void A_landing_stored_before_the_counts_goes_by_the_final_seasons_rank(int rank, int of, string season)
    {
        Assert.EndsWith($"(typical: 8.2), and {season}.", Said(new Landing("sticks", 9.1, 8.2, 0.9, rank, of)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sticks", "the final season holds up")]
    [InlineData("finale-lets-down", "the final season holds up")]
    [InlineData("great-finale", "the final season rates well below the first")]
    [InlineData("fizzles", "the final season rates well below the first")]
    public void With_two_seasons_the_last_either_holds_up_or_rates_well_below_the_first(string verdict, string season)
    {
        Assert.EndsWith($"(typical: 8.2), and {season}.", Said(Counted(verdict, seasons: 1)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 4, 4, "the final season is its best")]
    [InlineData(0, 3, 4, "the final season ties for its best")]
    [InlineData(4, 0, 4, "the final season is its weakest")]
    [InlineData(3, 0, 4, "the final season ties for its weakest")]
    [InlineData(1, 3, 4, "the final season is its 2nd best of 5")]
    [InlineData(2, 2, 4, "the final season is its 3rd best of 5")]
    [InlineData(3, 1, 4, "the final season is its 4th best of 5")]
    [InlineData(10, 4, 14, "the final season is its 11th best of 15")]
    [InlineData(11, 3, 14, "the final season is its 12th best of 15")]
    [InlineData(12, 2, 14, "the final season is its 13th best of 15")]
    [InlineData(20, 4, 24, "the final season is its 21st best of 25")]
    public void With_more_seasons_the_last_is_ranked_among_them_with_ties_said_as_ties(int higher, int lower, int others, string season)
    {
        Assert.EndsWith($"(typical: 8.2), and {season}.", Said(Counted(seasons: others, seasonsHigher: higher, seasonsLower: lower)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_show_of_one_season_says_nothing_of_its_final_season()
    {
        Assert.Equal("Sticks the landing The finale rates 9.1, higher than any other episode (typical: 8.2).", Said(Counted()));
    }
}
