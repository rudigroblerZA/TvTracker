using static Analytics.UnitTests.Build;

namespace Analytics.UnitTests;

/// <summary>
/// The discovery lists' rules: which shows get on each list, in what order, what a genre's list holds and how long a
/// list is.
/// </summary>
public class DiscoveryListsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LongAgo = new(2015, 1, 5, 2, 0, 0, TimeSpan.Zero);

    private static ShowCopy Titled(string title, double? rating = 8.0, double popularity = 50, params string[] genres)
    {
        var show = Show(rating: rating, genres: genres);
        show.Title = title;
        show.Popularity = popularity;
        return show;
    }

    private static DiscoveryCandidate Candidate(ShowCopy show, int aired = 10, bool wellRated = true, double? spread = null,
        int followers = 0, string[]? tags = null, double? ours = null, int runtime = 600, GetsGoodTurn? turn = null,
        Landing? landing = null, WorthIt? worthIt = null, (EpisodeCopy Finale, double Score)[]? finales = null) =>
        new(show, aired, wellRated, spread is { } s ? new Consistency(s, "steady") : null, followers, finales ?? [],
            (tags ?? []).Select(t => new ShowTag(t, t, "")).ToList(), ours, runtime, turn, landing, worthIt);

    private static List<DiscoveryEntry> Of(IEnumerable<DiscoveryEntry> entries, string list, string genre = "") =>
        entries.Where(e => e.List == list && e.Genre == genre).ToList();

    private static List<string> Titles(IEnumerable<DiscoveryEntry> entries, string list, string genre = "") =>
        Of(entries, list, genre).OrderBy(e => e.Rank).Select(e => e.ShowTitle).ToList();

    [Fact]
    public void No_shows_make_no_lists()
    {
        Assert.Empty(DiscoveryLists.Ranked([]));
    }

    [Fact]
    public void A_hidden_gem_is_rated_7_5_or_more_and_outside_the_most_popular_40_percent_best_rated_then_least_popular_first()
    {
        // Ten shows: the four most popular are the top 40%, and a gem is less popular than the last of them (7).
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Famous 10", 9.0, 10)),
            Candidate(Titled("Famous 9", 9.0, 9)),
            Candidate(Titled("Famous 8", 9.0, 8)),
            Candidate(Titled("Famous 7", 9.0, 7)),
            Candidate(Titled("First outside the top", 9.0, 6)),
            Candidate(Titled("Just under the cutoff", 8.0, 5)),
            Candidate(Titled("Quieter and as good", 8.0, 4)),
            Candidate(Titled("Rated 7.5", 7.5, 3)),
            Candidate(Titled("Rated 7.4", 7.4, 2)),
            Candidate(Titled("Best and quietest", 9.0, 1))
        ];

        var gems = Of(DiscoveryLists.Ranked(candidates), DiscoveryLists.HiddenGems);

        Assert.Equal(["Best and quietest", "First outside the top", "Quieter and as good", "Just under the cutoff", "Rated 7.5"], gems.Select(e => e.ShowTitle));
        Assert.Equal([0, 1, 2, 3, 4], gems.Select(e => e.Rank));
        // The value is the show's rating, and no episode is named.
        Assert.Equal([9.0, 9.0, 8.0, 8.0, 7.5], gems.Select(e => e.Value));
        Assert.All(gems, e => Assert.Null(e.EpisodeId));
    }

    [Fact]
    public void A_hidden_gem_has_aired_is_rated_and_is_followed_by_fewer_than_five_of_our_users()
    {
        List<DiscoveryCandidate> candidates =
        [
            .. Enumerable.Range(6, 5).Select(p => Candidate(Titled($"Popular and middling {p}", 7.0, p))),
            Candidate(Titled("Followed by five", 9.0, 1), followers: InsightRules.MinUsersToShow),
            Candidate(Titled("Nothing aired", 9.0, 2), aired: 0),
            Candidate(Titled("Followed by four", 9.0, 3), followers: InsightRules.MinUsersToShow - 1),
            Candidate(Titled("Unrated", null, 4))
        ];

        Assert.Equal(["Followed by four"], Titles(DiscoveryLists.Ranked(candidates), DiscoveryLists.HiddenGems));
    }

    [Fact]
    public void A_catalog_too_small_to_have_a_most_popular_share_has_gems_too()
    {
        // 40% of two shows is less than one show: neither is "too popular".
        List<DiscoveryCandidate> candidates = [Candidate(Titled("One", 8.0, 10)), Candidate(Titled("Two", 8.0, 5))];

        Assert.Equal(["Two", "One"], Titles(DiscoveryLists.Ranked(candidates), DiscoveryLists.HiddenGems));
        Assert.Equal(double.PositiveInfinity, DiscoveryLists.PopularCutoff([10, 5]));
        Assert.Equal(7, DiscoveryLists.PopularCutoff([10, 9, 8, 7, 6, 5, 4, 3, 2, 1]));
    }

    [Fact]
    public void A_lift_of_exactly_the_minimum_counts_as_worth_the_wait_whatever_floating_point_makes_of_it() =>
        // 8.1 - 7.7 is 0.39999999999999947 in floating point.
        Assert.True(InsightMath.Reaches(8.1 - 7.7, DiscoveryLists.WorthTheWaitMinLift));

    [Fact]
    public void The_popular_cutoff_is_the_whole_catalogs_in_a_genres_list_too()
    {
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Drama 10", 8.0, 10, "Drama")),
            Candidate(Titled("Drama 9", 8.0, 9, "Drama")),
            Candidate(Titled("Drama 8", 8.0, 8, "Drama")),
            Candidate(Titled("The most popular comedy", 8.0, 3, "Comedy")),
            Candidate(Titled("A quiet comedy", 8.0, 2, "Comedy"))
        ];

        var entries = DiscoveryLists.Ranked(candidates);

        // The two most popular of the five are the top 40%: the third drama is outside it, and so are both comedies,
        // though one leads its genre.
        Assert.Equal(["Drama 8"], Titles(entries, DiscoveryLists.HiddenGems, "Drama"));
        Assert.Equal(["A quiet comedy", "The most popular comedy"], Titles(entries, DiscoveryLists.HiddenGems, "Comedy"));
    }

    [Fact]
    public void The_consistency_lists_take_well_rated_shows_with_a_spread_from_7_5_for_steady_and_7_0_for_rollercoasters()
    {
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Steady", 8.0), spread: 0.2),
            Candidate(Titled("Rated 7.0", 7.0), spread: 0.9),
            Candidate(Titled("Rated 6.9", 6.9), spread: 0.95),
            Candidate(Titled("Steadier", 7.5), spread: 0.1),
            Candidate(Titled("As steady and better rated", 9.0), spread: 0.2),
            Candidate(Titled("Rated 7.4", 7.4), spread: 0.05),
            Candidate(Titled("Thinly rated", 9.0), wellRated: false, spread: 0.01),
            Candidate(Titled("No spread", 9.0))
        ];

        var entries = DiscoveryLists.Ranked(candidates);

        // Least spread first; the better rated of two with the same spread.
        var steady = Of(entries, DiscoveryLists.MostConsistent);
        Assert.Equal(["Steadier", "As steady and better rated", "Steady"], steady.Select(e => e.ShowTitle));
        Assert.Equal([0.1, 0.2, 0.2], steady.Select(e => e.Value));
        // Most spread first; the better rated of two with the same spread, so the order is the same every run.
        var rollercoasters = Of(entries, DiscoveryLists.Rollercoasters);
        Assert.Equal(["Rated 7.0", "As steady and better rated", "Steady", "Steadier", "Rated 7.4"], rollercoasters.Select(e => e.ShowTitle));
        Assert.Equal([0.9, 0.2, 0.2, 0.1, 0.05], rollercoasters.Select(e => e.Value));
    }

    [Fact]
    public void Best_finales_go_by_score_then_the_more_popular_show_and_name_the_episode()
    {
        var quiet = Titled("Quiet", 8.0, 10);
        var popular = Titled("Popular", 8.0, 90);
        var quietFinale = Episode(quiet, 1, 8, LongAgo, 9.4, "Quiet's finale");
        var popularFinale = Episode(popular, 2, 10, LongAgo, 9.6, "Popular's finale");
        var popularOther = Episode(popular, 1, 10, LongAgo, 9.1);
        List<DiscoveryCandidate> candidates =
        [
            Candidate(quiet, finales: [(quietFinale, 9.5)]),
            Candidate(popular, finales: [(popularFinale, 9.5), (popularOther, 9.0)]),
            Candidate(Titled("No finales"))
        ];

        var finales = Of(DiscoveryLists.Ranked(candidates), DiscoveryLists.BestFinales);

        Assert.Equal([popularFinale.EpisodeId, quietFinale.EpisodeId, popularOther.EpisodeId], finales.Select(e => e.EpisodeId));
        Assert.Equal([0, 1, 2], finales.Select(e => e.Rank));
        // The value is the finale's own rating, not its score.
        Assert.Equal([9.6, 9.4, 9.1], finales.Select(e => e.Value));
        Assert.Equal((popular.ShowId, "Popular", 2, 10, "Popular's finale"),
            (finales[0].ShowId, finales[0].ShowTitle, finales[0].SeasonNumber!.Value, finales[0].EpisodeNumber!.Value, finales[0].EpisodeTitle));
    }

    [Fact]
    public void The_binge_lists_hold_the_tagged_shows_best_rated_first_then_most_popular_with_minutes_as_the_value()
    {
        string[] bingeable = [ShowTags.Bingeable];
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Unrated", null, 99), tags: bingeable, runtime: 100),
            Candidate(Titled("Quiet 8", 8.0, 10), tags: bingeable, runtime: 200),
            Candidate(Titled("Popular 8", 8.0, 90), tags: bingeable, runtime: 300),
            Candidate(Titled("Top", 9.0, 1), tags: bingeable, runtime: 400),
            Candidate(Titled("A weekend's worth", 9.5), tags: [ShowTags.WeekendBinge], runtime: 500),
            Candidate(Titled("Untagged", 9.9))
        ];

        var entries = DiscoveryLists.Ranked(candidates);

        var binges = Of(entries, DiscoveryLists.Bingeable);
        Assert.Equal(["Top", "Popular 8", "Quiet 8", "Unrated"], binges.Select(e => e.ShowTitle));
        Assert.Equal([400, 300, 200, 100], binges.Select(e => e.Value));
        var weekend = Assert.Single(Of(entries, DiscoveryLists.WeekendBinges));
        Assert.Equal(("A weekend's worth", 500), (weekend.ShowTitle, weekend.Value));
    }

    [Fact]
    public void Fan_favourites_put_our_users_favourites_first_then_the_providers_and_show_stars_only_for_ours()
    {
        string[] favourite = [ShowTags.FanFavorite];
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Provider's 8.5, quiet", 8.5, 10), tags: favourite),
            Candidate(Titled("Provider's 8.5, popular", 8.5, 90), tags: favourite),
            Candidate(Titled("Provider's 9.0", 9.0), tags: favourite),
            Candidate(Titled("Ours 4.2", 8.0), tags: favourite, ours: 4.2),
            Candidate(Titled("Ours 4.3", 9.5), tags: favourite, ours: ShowTags.FanFavoriteMinStars),
            Candidate(Titled("Ours 4.5", 7.0), tags: favourite, ours: 4.5),
            Candidate(Titled("Untagged", 9.9), ours: 5.0)
        ];

        var favourites = Of(DiscoveryLists.Ranked(candidates), DiscoveryLists.FanFavorites);

        // Under 4.3 stars it's a favourite by the provider's rating, but its stars still order it ahead of shows with none.
        Assert.Equal(["Ours 4.5", "Ours 4.3", "Ours 4.2", "Provider's 9.0", "Provider's 8.5, popular", "Provider's 8.5, quiet"],
            favourites.Select(e => e.ShowTitle));
        Assert.Equal([4.5, 4.3, 0, 0, 0, 0], favourites.Select(e => e.Value));
    }

    [Fact]
    public void Worth_the_wait_takes_a_lift_of_0_4_on_a_show_rated_7_5_most_popular_first_and_names_where_it_turns()
    {
        static GetsGoodTurn Turn(double before, double after) => new(Guid.NewGuid(), 2, 3, "Where it turns", 12, 540, before, after);
        var lift = Turn(7.0, 7.4);
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Big lift, obscure", 8.0, 1), turn: Turn(7.0, 9.0)),
            Candidate(Titled("Lift 0.4", 8.0, 10), turn: lift),
            Candidate(Titled("Lift 0.3", 8.0, 80), turn: Turn(7.0, 7.3)),
            Candidate(Titled("Rated 7.4", 7.4, 80), turn: Turn(7.0, 8.0)),
            Candidate(Titled("Rated 7.5, popular", 7.5, 90), turn: Turn(7.0, 8.0)),
            Candidate(Titled("Good from the start", 9.0, 99))
        ];

        var waits = Of(DiscoveryLists.Ranked(candidates), DiscoveryLists.WorthTheWait);

        Assert.Equal(["Rated 7.5, popular", "Lift 0.4", "Big lift, obscure"], waits.Select(e => e.ShowTitle));
        // The value is the lift, to two decimals.
        Assert.Equal([1.0, 0.4, 2.0], waits.Select(e => e.Value));
        Assert.Equal((lift.EpisodeId, 2, 3, "Where it turns"),
            (waits[1].EpisodeId!.Value, waits[1].SeasonNumber!.Value, waits[1].EpisodeNumber!.Value, waits[1].EpisodeTitle));
    }

    [Fact]
    public void Great_endings_are_shows_rated_7_5_that_stick_the_landing_most_popular_first_without_naming_the_finale()
    {
        static Landing Landing(string verdict, double finale) => new(verdict, finale, 8.0, 0.9, null, 0);
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Quiet, best finale", 8.0, 10), landing: Landing(LandingVerdicts.Sticks, 9.9)),
            Candidate(Titled("As popular, lesser finale", 8.0, 50), landing: Landing(LandingVerdicts.Sticks, 9.0)),
            Candidate(Titled("As popular, better finale", 8.0, 50), landing: Landing(LandingVerdicts.Sticks, 9.5)),
            Candidate(Titled("Popular, rated 7.5", 7.5, 90), landing: Landing(LandingVerdicts.Sticks, 8.5)),
            Candidate(Titled("Rated 7.4", 7.4, 99), landing: Landing(LandingVerdicts.Sticks, 9.9)),
            Candidate(Titled("A great finale only", 9.0, 99), landing: Landing(LandingVerdicts.GreatFinale, 9.9)),
            Candidate(Titled("Still running", 9.0, 99))
        ];

        var endings = Of(DiscoveryLists.Ranked(candidates), DiscoveryLists.GreatEndings);

        Assert.Equal(["Popular, rated 7.5", "As popular, better finale", "As popular, lesser finale", "Quiet, best finale"],
            endings.Select(e => e.ShowTitle));
        Assert.Equal([8.5, 9.5, 9.0, 9.9], endings.Select(e => e.Value));
        Assert.All(endings, e => Assert.Equal((null, null, null, null), (e.EpisodeId, e.SeasonNumber, e.EpisodeNumber, e.EpisodeTitle)));
    }

    [Fact]
    public void Worth_your_time_holds_the_worth_it_verdicts_by_score_then_popularity()
    {
        static WorthIt Scored(int score, string verdict) => new(score, verdict, 8.0, 8.0, [], 600, false);
        List<DiscoveryCandidate> candidates =
        [
            Candidate(Titled("Score 80", 8.0, 99), worthIt: Scored(80, WorthItVerdicts.WorthIt)),
            Candidate(Titled("Full marks, quiet", 8.0, 10), worthIt: Scored(100, WorthItVerdicts.WorthIt)),
            Candidate(Titled("Full marks, popular", 8.0, 90), worthIt: Scored(100, WorthItVerdicts.WorthIt)),
            Candidate(Titled("Mostly", 8.0, 99), worthIt: Scored(74, WorthItVerdicts.Mostly)),
            Candidate(Titled("Not scored", 9.9, 99))
        ];

        var worth = Of(DiscoveryLists.Ranked(candidates), DiscoveryLists.WorthYourTime);

        Assert.Equal(["Full marks, popular", "Full marks, quiet", "Score 80"], worth.Select(e => e.ShowTitle));
        Assert.Equal([100, 100, 80], worth.Select(e => e.Value));
    }

    [Fact]
    public void Each_genre_gets_its_own_lists_ranked_from_the_top_beside_the_overall_ones()
    {
        var both = Titled("Both", 8.0, 50, "Drama", "Comedy");
        List<DiscoveryCandidate> candidates =
        [
            Candidate(both, spread: 0.3),
            Candidate(Titled("Comedy", 8.0, 50, "Comedy"), spread: 0.2),
            Candidate(Titled("Drama", 8.0, 50, "Drama"), spread: 0.1),
            Candidate(Titled("No genre"), spread: 0.25)
        ];

        var entries = DiscoveryLists.Ranked(candidates);

        Assert.Equal(["", "Comedy", "Drama"], entries.Select(e => e.Genre).Distinct().Order());
        Assert.Equal(["Drama", "Comedy", "No genre", "Both"], Titles(entries, DiscoveryLists.MostConsistent));
        Assert.Equal(["Drama", "Both"], Titles(entries, DiscoveryLists.MostConsistent, "Drama"));
        Assert.Equal(["Comedy", "Both"], Titles(entries, DiscoveryLists.MostConsistent, "Comedy"));
        Assert.Equal([0, 1], Of(entries, DiscoveryLists.MostConsistent, "Drama").Select(e => e.Rank));
        Assert.Equal((both.ShowId, both.PosterUrl, both.ExternalRating),
            Of(entries, DiscoveryLists.MostConsistent, "Comedy").Select(e => (e.ShowId, e.PosterUrl, e.ShowExternalRating)).Last());
    }

    [Fact]
    public void A_list_stops_at_thirty_shows()
    {
        var candidates = Enumerable.Range(0, DiscoveryLists.ListLength + 5)
            .Select(p => Candidate(Titled($"Show {p}", 8.0, p, "Drama"), tags: [ShowTags.Bingeable]))
            .ToList();

        var entries = DiscoveryLists.Ranked(candidates);

        foreach (var genre in new[] { "", "Drama" })
        {
            var list = Of(entries, DiscoveryLists.Bingeable, genre);
            Assert.Equal(Enumerable.Range(0, 30), list.Select(e => e.Rank));
            Assert.Equal(("Show 34", "Show 5"), (list[0].ShowTitle, list[^1].ShowTitle));
        }
    }

    [Fact]
    public void A_shows_finales_are_the_rated_last_episodes_of_its_fully_aired_regular_seasons_with_enough_rated_episodes()
    {
        var show = Show();
        List<EpisodeCopy> episodes =
        [
            // Specials are never a season of the show.
            .. Season(show, 0, LongAgo.AddMonths(-6), Repeat(9.9, 4)),
            .. Season(show, 1, LongAgo, [.. Repeat(8.0, 5), 9.0]),
            // Two rated episodes: under the minimum for a season's rating to count.
            .. Season(show, 2, LongAgo.AddYears(1), [.. Repeat(null, 4), 8.0, 9.5]),
            // The finale itself isn't rated.
            .. Season(show, 3, LongAgo.AddYears(2), [.. Repeat(8.0, 5), null]),
            // Three aired, three to come.
            .. Season(show, 4, Now.AddDays(-14), Repeat(9.0, 6))
        ];

        var finales = DiscoveryLists.FinalesOf(Context(Now, show, episodes));

        Assert.Equal([(1, 6)], finales.Select(e => (e.SeasonNumber, e.EpisodeNumber)));
    }

    [Fact]
    public void A_show_brings_its_two_best_finales_by_list_score_and_what_its_document_says()
    {
        var show = Show(rating: 8.0);
        List<EpisodeCopy> episodes =
        [
            .. Season(show, 1, LongAgo, [.. Repeat(8.0, 5), 8.5]),
            .. Season(show, 2, LongAgo.AddYears(1), [.. Repeat(8.0, 5), 9.5]),
            .. Season(show, 3, LongAgo.AddYears(2), [.. Repeat(8.0, 5), 9.0])
        ];
        var turn = new GetsGoodTurn(episodes[3].EpisodeId, 1, 4, "Turn", 3, 135, 7.0, 8.0);
        var document = Document(show, Now) with
        {
            Rating = new RatingPair(8.0, 4.4, 6),
            Run = new RunFacts(3, 18, 810, null, null, null),
            Tags = [new ShowTag(ShowTags.Bingeable, "Bingeable", "")],
            Patterns = new EpisodePatterns(null, [], new Consistency(0.4, "varied"), null),
            GetsGood = new GetsGood(false, 7.0, 8.0, turn)
        };

        var candidate = DiscoveryLists.CandidateOf(Context(Now, show, episodes, followers: ["ana", "ben", "cy"]), document);

        // The show's rating plus how far the finale stands above its mean episode (147 / 18).
        Assert.Equal([2, 3], candidate.Finales.Select(f => f.Finale.SeasonNumber));
        Assert.Equal([8.0 + (9.5 - 147.0 / 18), 8.0 + (9.0 - 147.0 / 18)], candidate.Finales.Select(f => f.Score));
        Assert.Equal((18, true, 3, 4.4, 810), (candidate.AiredEpisodes, candidate.WellRated, candidate.Followers, candidate.OurRating, candidate.RuntimeMinutes));
        Assert.Equal((0.4, turn), (candidate.Consistency!.Spread, candidate.Turn));
        Assert.True(candidate.Has(ShowTags.Bingeable));
        Assert.False(candidate.Has(ShowTags.WeekendBinge));
    }

    [Fact]
    public void A_thinly_rated_show_brings_no_finales()
    {
        var show = Show(rating: 8.0);
        // Four of ten aired episodes rated: under half, and under five.
        var episodes = Season(show, 1, LongAgo, [.. Repeat(null, 6), .. Repeat(9.0, 4)]);

        var candidate = DiscoveryLists.CandidateOf(Context(Now, show, episodes), Document(show, Now));

        Assert.False(candidate.WellRated);
        Assert.Empty(candidate.Finales);
    }
}
