namespace Analytics.UnitTests;

/// <summary>
/// When a season's "Call it" predictions are scored, and with what: the season must be over and have enough rated
/// episodes.
/// </summary>
public class SeasonCallScoreTests
{
    private static (int SeasonNumber, double? ExternalRating)[] Season(int number, params double?[] ratings) =>
        ratings.Select(r => (number, r)).ToArray();

    [Theory]
    // The season verdict is about this season.
    [InlineData(2, false, false, true)]
    // A later season has aired.
    [InlineData(null, true, false, true)]
    // The show has ended.
    [InlineData(null, false, true, true)]
    // Still airing, as far as anyone can tell.
    [InlineData(null, false, false, false)]
    // The verdict is about another season.
    [InlineData(1, false, false, false)]
    [InlineData(3, false, false, false)]
    public void A_season_is_over_once_its_verdict_is_in_a_later_season_has_aired_or_the_show_has_ended(
        int? verdictSeason, bool laterSeasonAired, bool showEnded, bool scored)
    {
        (int, double?)[] aired = [.. Season(1, 9.0, 9.0, 9.0), .. Season(2, 8.0, 8.0, 8.0), .. laterSeasonAired ? Season(3, [null]) : Season(3)];
        double? expected = scored ? 8.0 : null;

        Assert.Equal(expected, Calls.SeasonScore(2, verdictSeason, showEnded, aired));
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(3, 8.0)]
    public void A_season_that_is_over_waits_until_three_of_its_episodes_are_rated(int rated, double? score)
    {
        (int, double?)[] aired = [.. Season(1, Enumerable.Repeat<double?>(8.0, rated).ToArray()), .. Season(1, null, null)];

        Assert.Equal(score, Calls.SeasonScore(1, verdictSeason: 1, showEnded: true, aired));
    }

    [Fact]
    public void The_score_is_the_average_of_the_seasons_own_rated_episodes_to_two_decimals()
    {
        (int, double?)[] aired = [.. Season(0, 1.0, 1.0, 1.0), .. Season(1, 9.9, 9.9, 9.9), .. Season(2, 7.0, null, 7.0, 7.1), .. Season(3, 5.0)];

        // 21.1 over three: the unrated episode and the other seasons' aren't in it.
        Assert.Equal(7.03, Calls.SeasonScore(2, null, false, aired));
    }

    [Fact]
    public void A_season_with_nothing_aired_is_not_scored_even_when_the_show_has_ended()
    {
        Assert.Null(Calls.SeasonScore(4, null, true, Season(3, 8.0, 8.0, 8.0)));
    }
}
