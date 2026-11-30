using static Analytics.UnitTests.Build;

namespace Analytics.UnitTests;

/// <summary>
/// The top-episode lists' rules: which of a show's episodes may enter, the order, the lists per genre and their length.
/// </summary>
public class TopEpisodeListsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LongAgo = new(2015, 1, 5, 2, 0, 0, TimeSpan.Zero);

    private static ShowCopy Titled(string title, double popularity, params string[] genres)
    {
        var show = Show(genres: genres);
        show.Title = title;
        show.Popularity = popularity;
        return show;
    }

    private static TopEpisodeCandidate Candidate(ShowCopy show, double score, int number = 1, (int Sum, int Count) ours = default) =>
        new(show, Episode(show, 1, number, LongAgo, 9.0), ours, score);

    [Fact]
    public void A_show_brings_its_two_best_rated_episodes_scored_against_its_own_mean()
    {
        var show = Show(rating: 8.0);
        var episodes = Season(show, 1, LongAgo, 7.0, 7.0, 7.0, 7.0, 9.5, 8.5, 9.0, 7.0);
        var context = Context(Now, show, episodes);
        // Five ratings from our users show; two don't, so they aren't carried at all.
        context.Sources.EpisodeRatings[episodes[4].EpisodeId] = (22, InsightRules.MinRatingsToShow);
        context.Sources.EpisodeRatings[episodes[6].EpisodeId] = (8, 2);

        var candidates = TopEpisodeLists.CandidatesOf(context).ToList();

        Assert.Equal([5, 7], candidates.Select(c => c.Episode.EpisodeNumber));
        // The show's rating plus how far the episode stands above its mean episode (62 / 8).
        Assert.Equal([8.0 + (9.5 - 7.75), 8.0 + (9.0 - 7.75)], candidates.Select(c => c.Score));
        Assert.Equal([(22, 5), (0, 0)], candidates.Select(c => c.Ours));
        Assert.All(candidates, c => Assert.Same(show, c.Show));
    }

    [Theory]
    // Five of ten aired episodes rated is enough; four isn't, nor is a show without a rating of its own.
    [InlineData(5, 8.0, 2)]
    [InlineData(4, 8.0, 0)]
    [InlineData(5, null, 0)]
    public void Only_a_well_rated_shows_episodes_may_enter(int ratedEpisodes, double? showRating, int candidates)
    {
        var show = Show(rating: showRating);
        var episodes = Season(show, 1, LongAgo, [.. Repeat(null, 10 - ratedEpisodes), .. Repeat(9.0, ratedEpisodes)]);

        Assert.Equal(candidates, TopEpisodeLists.CandidatesOf(Context(Now, show, episodes)).Count());
    }

    [Fact]
    public void Episodes_rank_by_score_and_a_tie_goes_to_the_more_popular_show()
    {
        var quiet = Titled("Quiet", 10);
        var popular = Titled("Popular", 90);

        var ranked = TopEpisodeLists.Ranked([Candidate(quiet, 9.0, 1), Candidate(quiet, 9.5, 2), Candidate(popular, 9.0, 3), Candidate(popular, 8.0, 4)]);

        Assert.Equal([("Quiet", 2), ("Popular", 3), ("Quiet", 1), ("Popular", 4)], ranked.Select(e => (e.Show.Title, e.Episode.EpisodeNumber)));
        Assert.Equal([0, 1, 2, 3], ranked.Select(e => e.Rank));
        Assert.All(ranked, e => Assert.Equal("", e.Genre));
    }

    [Fact]
    public void Each_genre_gets_its_own_list_ranked_from_the_top()
    {
        var drama = Titled("Drama", 50, "Drama");
        var comedy = Titled("Comedy", 50, "Comedy");
        var both = Titled("Both", 50, "Comedy", "Drama");

        var ranked = TopEpisodeLists.Ranked([Candidate(drama, 9.0), Candidate(comedy, 9.5), Candidate(both, 8.0), Candidate(Titled("No genre", 50), 9.9)]);

        Assert.Equal(["No genre", "Comedy", "Drama", "Both"], ranked.Where(e => e.Genre == "").Select(e => e.Show.Title));
        Assert.Equal([("Drama", 0), ("Both", 1)], ranked.Where(e => e.Genre == "Drama").Select(e => (e.Show.Title, e.Rank)));
        Assert.Equal([("Comedy", 0), ("Both", 1)], ranked.Where(e => e.Genre == "Comedy").Select(e => (e.Show.Title, e.Rank)));
        Assert.Equal(["", "Comedy", "Drama"], ranked.Select(e => e.Genre).Distinct().Order());
    }

    [Fact]
    public void A_list_stops_at_fifty_episodes()
    {
        var candidates = Enumerable.Range(0, TopEpisodeLists.TopEpisodesPerList + 5)
            .Select(i => Candidate(Titled($"Show {i}", 50, "Drama"), 9.0 - i * 0.01))
            .ToList();

        var ranked = TopEpisodeLists.Ranked(candidates);

        foreach (var genre in new[] { "", "Drama" })
        {
            var list = ranked.Where(e => e.Genre == genre).ToList();
            Assert.Equal(Enumerable.Range(0, 50), list.Select(e => e.Rank));
            Assert.Equal(("Show 0", "Show 49"), (list[0].Show.Title, list[^1].Show.Title));
        }
    }

    [Fact]
    public void Our_users_average_shows_from_five_ratings()
    {
        var show = Titled("Show", 50);

        var ranked = TopEpisodeLists.Ranked([Candidate(show, 9.0, 1, (22, 5)), Candidate(show, 8.0, 2, (16, 4)), Candidate(show, 7.0, 3)]);

        Assert.Equal([(4.4, 5), (null, 4), (null, 0)], ranked.Select(e => (e.OurRating, e.OurRatingCount)));
    }
}
