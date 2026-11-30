using TvTracker.IntegrationEvents;

namespace Analytics.UnitTests;

/// <summary>
/// "Call it": what counts as a call, which season is open, and which seasons a viewer is offered.
/// </summary>
public class CallRulesTests
{
    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:000000000000}");

    private static ShowCopy Show(int n, ShowStatus status = ShowStatus.Airing, double popularity = 0) =>
        new() { ShowId = Id(n), Title = $"Show {n}", Status = status, Popularity = popularity };

    [Theory]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(7.25, true)]
    [InlineData(0.99, false)]
    [InlineData(10.01, false)]
    [InlineData(double.NaN, false)]
    public void A_call_is_a_rating_from_one_to_ten(double rating, bool accepted) => Assert.Equal(accepted, Calls.Accepts(rating));

    [Fact]
    public void A_call_is_kept_to_one_decimal() => Assert.Equal(7.3, Calls.Kept(7.26));

    [Fact]
    public void The_open_season_is_the_one_after_the_latest_to_air_and_the_first_for_a_show_yet_to_air()
    {
        Assert.Equal(4, Calls.OpenSeason(3));
        Assert.Equal(1, Calls.OpenSeason(null));
    }

    [Fact]
    public void A_viewer_is_offered_the_open_season_of_running_shows_they_follow_and_have_not_called()
    {
        var shows = new[] { Show(1), Show(2, ShowStatus.Ended), Show(3), Show(4), Show(5, ShowStatus.Cancelled) }.ToDictionary(s => s.ShowId);
        var latest = new Dictionary<Guid, int> { [Id(1)] = 2, [Id(2)] = 5, [Id(3)] = 1, [Id(5)] = 1 };

        var offered = Calls.Suggestions(
            // The sixth isn't in the catalog copy; the fourth has aired nothing; the second and fifth are over.
            [Id(1), Id(2), Id(3), Id(4), Id(5), Id(6)], shows, latest,
            // Season 2 of the third is called, which isn't its open season (2 is; 1 has aired): so it is left out.
            new HashSet<(Guid, int)> { (Id(3), 2) }, new Dictionary<(Guid, int), DateTimeOffset?>());

        var only = Assert.Single(offered);
        Assert.Equal((Id(1), 3, "open"), (only.ShowId, only.SeasonNumber, only.State));
    }

    [Fact]
    public void Offers_with_a_premiere_date_come_first_soonest_leading_then_the_rest_by_popularity_twelve_at_most()
    {
        var day = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var shows = Enumerable.Range(1, 15).Select(n => Show(n, popularity: n)).ToDictionary(s => s.ShowId);
        var latest = shows.Keys.ToDictionary(id => id, _ => 1);
        var premieres = new Dictionary<(Guid, int), DateTimeOffset?> { [(Id(2), 2)] = day.AddDays(9), [(Id(3), 2)] = day.AddDays(1) };

        var offered = Calls.Suggestions(shows.Keys, shows, latest, new HashSet<(Guid, int)>(), premieres);

        Assert.Equal(Calls.MaxSuggestions, offered.Count);
        // The two with dates, then the most popular of the rest.
        Assert.Equal([Id(3), Id(2), Id(15), Id(14)], offered.Take(4).Select(c => c.ShowId));
    }
}
