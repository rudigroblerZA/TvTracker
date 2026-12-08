using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's seasons charted by rating, beyond what <see cref="ShowInsightsPanelTests"/> reads of the chart in the
/// panel: when there is a chart at all, what it says in words, how a long run is squeezed, and the lines about
/// the trend and the peak.
/// </summary>
public class SeasonBySeasonCardTests : PageTests
{
    private static SeasonStats Season(int number, double? rating, double? ours = null, int ourCount = 0) => new(number, 10, 10, null, null, 45, new RatingPair(rating, ours, ourCount));

    private static ShowInsights Insights(params SeasonStats[] seasons) => new(Guid.NewGuid(), "Yellowstone", DateTime.UtcNow, new RatingPair(8.4, null, 0), seasons,
        null, null, null, [], new RunFacts(seasons.Length, 30, 1350, null, null, null), null, [], null, null, null, null, null);

    private static readonly ShowInsights Three = Insights(Season(1, 8.0), Season(2, 9.0, 4.5, 12), Season(3, 7.0)) with
    {
        BestSeason = new SeasonHighlight(2, 9.0, "external"),
        WorstSeason = new SeasonHighlight(3, 7.0, "external")
    };

    private IRenderedComponent<SeasonBySeasonCard> Open(ShowInsights insights) => Render<SeasonBySeasonCard>(p => p.Add(c => c.Insights, insights));

    [Fact]
    public void One_rated_season_is_nothing_to_chart()
    {
        var cut = Open(Insights(Season(1, 8.0), Season(2, null)));

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void The_chart_says_every_seasons_rating_in_words_and_each_column_its_own()
    {
        var cut = Open(Three);

        Assert.Equal("Season by season", cut.Find("h3").TextContent);
        Assert.Equal("Season ratings on TVmaze: season 1 8.0, season 2 9.0, season 3 7.0", cut.Find(".season-chart").GetAttribute("aria-label"));
        Assert.Equal(["Season 1: 8.0 on TVmaze", "Season 2: 9.0 on TVmaze, ★ 4.5 (12) from Couch Club users", "Season 3: 7.0 on TVmaze"],
            cut.FindAll(".season-col").Select(c => c.GetAttribute("title")));
        Assert.Equal(["8.0 S1", "9.0 S2", "7.0 S3"], cut.FindAll(".season-col").Select(Words));
    }

    [Fact]
    public void The_bars_are_scaled_across_the_shows_own_range()
    {
        var cut = Open(Three);

        Assert.Equal(["height:64%", "height:100%", "height:28%"], cut.FindAll(".season-bar").Select(b => b.GetAttribute("style")));
    }

    [Fact]
    public void With_three_seasons_the_best_and_weakest_are_marked_and_the_marks_explained()
    {
        var cut = Open(Three);

        Assert.Equal([false, true, false], cut.FindAll(".season-col").Select(c => c.ClassList.Contains("best")));
        Assert.Equal([false, false, true], cut.FindAll(".season-col").Select(c => c.ClassList.Contains("worst")));
        Assert.Equal("best season weakest", Text(cut.Find(".chart-legend")));
    }

    [Fact]
    public void With_two_seasons_neither_is_marked()
    {
        var cut = Open(Insights(Season(1, 8.0), Season(2, 9.0)) with { BestSeason = new SeasonHighlight(2, 9.0, "external"), WorstSeason = new SeasonHighlight(1, 8.0, "external") });

        Assert.Empty(cut.FindAll(".season-col.best, .season-col.worst, .chart-legend"));
        Assert.Equal(["8.0 S1", "9.0 S2"], cut.FindAll(".season-col").Select(Words));
    }

    [Fact]
    public void A_season_without_a_rating_is_left_out_of_the_chart()
    {
        var cut = Open(Insights(Season(1, 8.0), Season(2, null), Season(3, 7.0)));

        Assert.Equal(["8.0 S1", "7.0 S3"], cut.FindAll(".season-col").Select(Words));
    }

    [Fact]
    public void A_long_run_shows_only_the_best_and_weakest_ratings_and_labels_every_fifth_season()
    {
        var long1 = Insights([.. Enumerable.Range(1, 13).Select(n => Season(n, 7 + n * 0.1))]) with
        {
            BestSeason = new SeasonHighlight(13, 8.3, "external"),
            WorstSeason = new SeasonHighlight(1, 7.1, "external")
        };

        var cut = Open(long1);

        Assert.Contains("dense", cut.Find(".season-chart").ClassList);
        Assert.Equal(["7.1 S1", "", "", "", "S5", "", "", "", "", "S10", "", "", "8.3"], cut.FindAll(".season-col").Select(Words));
    }

    [Theory]
    [InlineData("rising", "Getting better season by season")]
    [InlineData("falling", "Rated lower season by season")]
    [InlineData("steady", "Consistently rated across seasons")]
    public void The_trend_across_seasons_is_said(string trend, string words)
    {
        var cut = Open(Three with { Trend = trend });

        Assert.Equal(words, Text(cut.Find("h3 + p")));
    }

    [Fact]
    public void Without_a_trend_or_a_peak_the_chart_stands_alone()
    {
        var cut = Open(Three);

        Assert.Equal(["best season weakest"], Texts(cut, "p"));
    }

    [Theory]
    [InlineData(3, null, true, "Still peaking: season 3 is its best yet (9.0).")]
    [InlineData(2, 3, false, "Peaked in season 2 (9.0); from season 3 on, it never got back there.")]
    [InlineData(2, null, false, "Peaked in season 2 (9.0) and held up afterwards.")]
    public void Where_the_show_peaked_and_what_came_after_is_said(int peak, int? decline, bool latest, string words)
    {
        var cut = Open(Three with { Patterns = new EpisodePatterns(null, [], null, new Arc(peak, 9.0, decline, latest)) });

        Assert.Equal(words, Text(cut.Find("p.small:not(.muted)")));
    }
}
