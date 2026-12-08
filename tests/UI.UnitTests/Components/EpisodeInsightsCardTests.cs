using Bunit;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's episodes in numbers: how even they are, how its finales do, the best of them (named only once
/// watched, under the spoiler shield) and how the ratings spread.
/// </summary>
public class EpisodeInsightsCardTests : PageTests
{
    private static readonly Guid Finale = Guid.NewGuid(), Pilot = Guid.NewGuid();

    private static readonly ShowInsights Bare = new(Guid.NewGuid(), "Yellowstone", DateTime.UtcNow, new RatingPair(8.4, null, 0), [], null, null, null, [],
        new RunFacts(3, 30, 1350, null, null, null), null, [], null, null, null, null, null);

    private static readonly TopEpisode[] Top =
    [
        new(Finale, 2, 10, "Sins of the Father", null, new RatingPair(9.6, 4.2, 12)),
        new(Pilot, 1, 1, "Daybreak", null, new RatingPair(null, null, 0))
    ];

    private static EpisodePatterns Patterns(FinaleStats? finales = null, Consistency? consistency = null, int seasonBests = 0) =>
        new(finales, [.. Enumerable.Range(1, seasonBests).Select(s => new SeasonBest(s, Guid.NewGuid(), s + 1, $"Best of {s}", 8 + s * 0.1))], consistency, null);

    private IRenderedComponent<EpisodeInsightsCard> Open(ShowInsights insights, IReadOnlySet<Guid>? watched = null) =>
        Render<EpisodeInsightsCard>(p => p.Add(c => c.Insights, insights).Add(c => c.Watched, watched));

    [Fact]
    public void With_nothing_known_about_the_episodes_there_is_no_card()
    {
        var cut = Open(Bare);

        Assert.Empty(cut.Markup.Trim());
    }

    [Theory]
    [InlineData("steady", "Episodes rarely stray far from the show's usual standard (spread 0.31).")]
    [InlineData("rollercoaster", "Episode quality swings widely, from standouts to misfires (spread 0.31).")]
    [InlineData("uneven", "Some episodes stand out, some dip (spread 0.31).")]
    public void How_even_the_episodes_are_is_put_in_a_sentence(string label, string sentence)
    {
        var cut = Open(Bare with { Patterns = Patterns(consistency: new Consistency(0.314, label)) });

        Assert.Equal("Episodes", cut.Find("h3").TextContent);
        Assert.Equal([sentence], Texts(cut, "p.small"));
    }

    [Theory]
    [InlineData(1, 1, 0.42, "The season finale rated 0.4 above the rest of the season.")]
    [InlineData(1, 0, -0.3, "The season finale rated 0.3 below the rest of the season.")]
    [InlineData(4, 2, 0.26, "Finales deliver: 2 of 4 rated above the rest of their season, by +0.3 on average.")]
    [InlineData(5, 1, -0.4, "Finales tend to fall short: only 1 of 5 rated above the rest of their season (-0.4 on average).")]
    public void How_the_finales_do_against_their_seasons_is_put_in_a_sentence(int seasons, int beat, double difference, string sentence)
    {
        var cut = Open(Bare with { Patterns = Patterns(new FinaleStats(seasons, beat, difference)) });

        Assert.Equal([sentence], Texts(cut, "p.small"));
    }

    [Fact]
    public void The_top_episodes_are_ranked_with_their_rating_and_what_members_gave_them()
    {
        var cut = Open(Bare with { TopEpisodes = Top });

        Assert.Equal(["Top episodes"], Texts(cut, "h4"));
        // One without a TVmaze rating, or without stars from members, leaves that out.
        Assert.Equal(["9.6S02E10 Sins of the Father · ★ 4.2 (12)", "S01E01 Daybreak"], Texts(cut, ".episode-rank li"));
        Assert.Equal([$"episodes/{Finale}", $"episodes/{Pilot}"], cut.FindAll(".episode-rank a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Under_the_spoiler_shield_an_episode_is_named_only_once_watched_until_the_reader_asks()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        Device.Preferences["spoiler-shield"] = "on";

        var cut = Open(Bare with { TopEpisodes = Top }, new HashSet<Guid> { Pilot });

        cut.WaitForAssertion(() => Assert.Equal(["9.6S02E10 Title hidden · ★ 4.2 (12)", "S01E01 Daybreak"], Texts(cut, ".episode-rank li")));

        cut.Find("button.spoiler-hidden").Click();

        Assert.Contains("Sins of the Father", Text(cut.Find(".episode-rank li")));
    }

    [Fact]
    public void The_best_of_each_season_is_listed_open_for_a_show_of_a_few_seasons()
    {
        var cut = Open(Bare with { Patterns = Patterns(seasonBests: 2) });

        Assert.Equal("Best episode of each season", Text(cut.Find("details summary")));
        Assert.True(cut.Find("details").HasAttribute("open"));
        Assert.Equal(["8.1 S01E02 Best of 1", "8.2 S02E03 Best of 2"], Texts(cut, "details li"));
    }

    [Fact]
    public void The_best_of_each_season_starts_closed_for_a_long_run_and_is_left_out_for_one_season()
    {
        var cut = Open(Bare with { Patterns = Patterns(seasonBests: 7) });

        Assert.False(cut.Find("details").HasAttribute("open"));
        Assert.Equal(7, cut.FindAll("details li").Count);

        cut = Open(Bare with { Patterns = Patterns(seasonBests: 1) });

        Assert.Empty(cut.FindAll("details"));
    }

    [Fact]
    public void The_spread_of_tvmaze_ratings_is_charted_against_its_fullest_bucket()
    {
        var cut = Open(Bare with { Histograms = new Histograms(null, [new HistogramBucket(7.5, 1), new HistogramBucket(8, 4), new HistogramBucket(8.5, 2)]) });

        Assert.Equal(["Episodes by TVmaze rating"], Texts(cut, "h4"));
        Assert.Equal(["7.5", "8", "8.5"], Texts(cut, ".column-label"));
        Assert.Equal(["1 episode rated 7.5–8.0", "4 episodes rated 8.0–8.5", "2 episodes rated 8.5–9.0"], cut.FindAll(".column").Select(c => c.GetAttribute("title")));
        Assert.Equal(["height:25%", "height:100%", "height:50%"], cut.FindAll(".column > span:first-child").Select(c => c.GetAttribute("style")));
    }

    [Fact]
    public void One_bucket_alone_is_no_chart()
    {
        var cut = Open(Bare with { Histograms = new Histograms(null, [new HistogramBucket(8, 4)]) });

        Assert.Empty(cut.FindAll(".columns, h4"));
    }

    [Fact]
    public void Members_stars_are_counted_from_five_down()
    {
        var cut = Open(Bare with { Histograms = new Histograms([0, 1, 2, 4, 7], []) });

        Assert.Equal(["Couch Club users (14 ratings)"], Texts(cut, "h4"));
        Assert.Equal(["5 ★ 7", "4 ★ 4", "3 ★ 2", "2 ★ 1", "1 ★ 0"], Texts(cut, "ul.bars li"));
        Assert.Contains("width:100%", cut.Find("ul.bars .bar").GetAttribute("style"));
    }

    [Fact]
    public void One_rating_from_members_is_said_as_one()
    {
        var cut = Open(Bare with { Histograms = new Histograms([0, 0, 0, 1, 0], []) });

        Assert.Equal(["Couch Club users (1 rating)"], Texts(cut, "h4"));
    }
}
