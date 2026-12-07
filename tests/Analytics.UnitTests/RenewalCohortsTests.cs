using TvTracker.IntegrationEvents;

namespace Analytics.UnitTests;

/// <summary>
/// Whether a show comes back: the share of comparable past seasons that were followed by another.
/// </summary>
public class RenewalCohortsTests
{
    private static readonly ILookup<Guid, AnnouncedSeason> NothingAnnounced = Array.Empty<AnnouncedSeason>().ToLookup(a => a.ShowId);

    private static ShowCopy Show(ShowStatus status) => new() { ShowId = Guid.NewGuid(), Title = "Test show", Status = status };

    /// <summary>
    /// Fully aired seasons of one show, a year apart from <paramref name="firstYear"/>, rated as given.
    /// </summary>
    private static List<SeasonRecord> Seasons(ShowCopy show, int firstYear, params double?[] ratings) =>
        ratings.Select((r, i) =>
        {
            var first = new DateTimeOffset(firstYear + i, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return new SeasonRecord(show.ShowId, i + 1, 10, 10, first, first.AddDays(70), r);
        }).ToList();

    /// <summary>
    /// Thirty ended shows of two seasons rated 8.0, first aired in 2016: thirty first seasons that came back and
    /// thirty second seasons that didn't.
    /// </summary>
    private static RenewalCohorts Trained() => RenewalCohorts.Train(
        Enumerable.Range(0, 30).Select(_ => Show(ShowStatus.Ended)).Select(s => (s, Seasons(s, 2016, 8.0, 8.0))), NothingAnnounced);

    [Fact]
    public void A_season_followed_by_another_came_back_and_an_ended_shows_last_did_not()
    {
        var model = Trained();

        Assert.Equal((60, 0.5), (model.Cases, model.Overall));
    }

    [Fact]
    public void A_running_shows_latest_season_is_left_out_unless_a_later_one_is_announced()
    {
        var running = Show(ShowStatus.Airing);
        var announced = Show(ShowStatus.Airing);
        (ShowCopy, List<SeasonRecord>)[] histories = [(running, Seasons(running, 2016, 8.0, 8.0)), (announced, Seasons(announced, 2016, 8.0, 8.0))];

        var model = RenewalCohorts.Train(histories, new List<AnnouncedSeason> { new() { ShowId = announced.ShowId, SeasonNumber = 3 } }.ToLookup(a => a.ShowId));

        // One first season each, and the announced show's second.
        Assert.Equal((3, 1), (model.Cases, model.Overall));
    }

    [Fact]
    public void A_season_still_airing_is_not_a_case()
    {
        var show = Show(ShowStatus.Ended);
        var seasons = Seasons(show, 2016, 8.0, 8.0);
        seasons[0] = seasons[0] with { Aired = 4 };

        Assert.Equal(1, RenewalCohorts.Train([(show, seasons)], NothingAnnounced).Cases);
    }

    [Fact]
    public void The_outlook_is_the_share_of_the_most_alike_group_with_thirty_seasons()
    {
        var show = Show(ShowStatus.Airing);

        var outlook = Trained().Forecast(Seasons(show, 2017, 8.2), seasonsSoFar: 1);

        Assert.Equal(new RenewalOutlook(1, 1, 30, "rated 8.0-8.5 after their first season, first aired 2015-2019", 0.5), outlook);
    }

    [Fact]
    public void With_too_few_alike_the_era_then_the_point_in_the_run_are_dropped()
    {
        var model = Trained();
        var show = Show(ShowStatus.Airing);

        // No shows from the 2020s: the same band and point in the run, whatever the era.
        Assert.Equal(new RenewalOutlook(1, 1, 30, "rated 8.0-8.5 after their first season", 0.5), model.Forecast(Seasons(show, 2021, 8.0), 1));
        // Nobody got to a third season: every season in the band.
        Assert.Equal(new RenewalOutlook(3, 0.5, 60, "rated 8.0-8.5", 0.5), model.Forecast(Seasons(show, 2016, 8.0, 8.0, 8.4), 3));
    }

    [Fact]
    public void No_outlook_for_an_unrated_season_or_one_with_nothing_comparable()
    {
        var model = Trained();
        var show = Show(ShowStatus.Airing);

        Assert.Null(model.Forecast(Seasons(show, 2016, [null]), 1));
        Assert.Null(model.Forecast(Seasons(show, 2016, 7.0), 1));
        // Twenty-nine alike is one short.
        var few = RenewalCohorts.Train(Enumerable.Range(0, 29).Select(_ => Show(ShowStatus.Ended)).Select(s => (s, Seasons(s, 2016, 8.0))), NothingAnnounced);
        Assert.Null(few.Forecast(Seasons(show, 2016, 8.0), 1));
    }
}
