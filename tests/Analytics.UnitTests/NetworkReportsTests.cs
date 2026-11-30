using TvTracker.IntegrationEvents;
using static Analytics.UnitTests.Build;

namespace Analytics.UnitTests;

/// <summary>
/// The network report cards' rules: what a show adds to its network's card, which networks get one, the catalog's
/// baseline, and how many shows, seasons or waits a figure needs behind it.
/// </summary>
public class NetworkReportsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LongAgo = new(2015, 1, 5, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Computed = Now.UtcDateTime;

    /// <summary>
    /// A season of eight episodes that took 50 days to air, <paramref name="aired"/> of them so far.
    /// </summary>
    private static SeasonRecord Aired(ShowCopy show, int number, DateTimeOffset first, int aired = 8) =>
        new(show.ShowId, number, 8, aired, first, aired > 0 ? first.AddDays(50) : null, 8.0);

    private static NetworkShowFacts Facts(string? network, double? rating = 8.0, double popularity = 50, bool ended = false,
        Landing? landing = null, bool dropsAtOnce = false, int decided = 0, int renewed = 0, double[]? waits = null, string title = "Test show")
    {
        var show = Show(ended ? ShowStatus.Ended : ShowStatus.Airing, rating);
        show.Network = network;
        show.Popularity = popularity;
        show.Title = title;
        return new NetworkShowFacts(show, landing, dropsAtOnce, decided, renewed, [.. waits ?? []]);
    }

    private static Landing Landed(string verdict, double finale = 8.0) => new(verdict, finale, 8.0, 0.5, null, 0);

    [Fact]
    public void A_running_shows_latest_season_is_still_open_and_the_earlier_ones_were_renewed()
    {
        var show = Show();
        SeasonRecord[] history = [Aired(show, 1, LongAgo), Aired(show, 2, LongAgo.AddYears(1)), Aired(show, 3, LongAgo.AddYears(2))];

        var facts = NetworkReports.FactsOf(Context(Now, show, [], history: history), Document(show, Now));

        Assert.Equal((2, 2), (facts.Decided, facts.Renewed));
        Assert.Same(show, facts.Show);
    }

    [Fact]
    public void A_later_season_listed_or_announced_decides_the_latest_aired_one()
    {
        var show = Show();
        SeasonRecord[] aired = [Aired(show, 1, LongAgo), Aired(show, 2, LongAgo.AddYears(1))];

        var announced = NetworkReports.FactsOf(
            Context(Now, show, [], [new AnnouncedSeason { ShowId = show.ShowId, SeasonNumber = 3 }], aired), Document(show, Now));
        var listed = NetworkReports.FactsOf(
            Context(Now, show, [], history: [.. aired, Aired(show, 3, Now.AddMonths(2), aired: 0)]), Document(show, Now));

        Assert.Equal((2, 2), (announced.Decided, announced.Renewed));
        Assert.Equal((2, 2), (listed.Decided, listed.Renewed));
    }

    [Fact]
    public void Every_season_of_an_ended_show_is_decided_and_its_last_wasnt_renewed()
    {
        var show = Show(ShowStatus.Ended);
        SeasonRecord[] history = [Aired(show, 1, LongAgo), Aired(show, 2, LongAgo.AddYears(1)), Aired(show, 3, LongAgo.AddYears(2))];

        var facts = NetworkReports.FactsOf(Context(Now, show, [], history: history), Document(show, Now));

        Assert.Equal((3, 2), (facts.Decided, facts.Renewed));
    }

    [Fact]
    public void A_wait_runs_from_a_seasons_last_aired_episode_to_the_next_seasons_first_and_seasons_that_overlap_have_none()
    {
        var show = Show();
        SeasonRecord[] history =
        [
            Aired(show, 1, LongAgo),
            // 300 days after season 1's last episode (day 50).
            Aired(show, 2, LongAgo.AddDays(350)),
            // Began before season 2 was over.
            Aired(show, 3, LongAgo.AddDays(380)),
            Aired(show, 4, LongAgo.AddDays(380 + 50 + 120.5)),
            // Nothing aired yet: no wait to it.
            Aired(show, 5, Now.AddMonths(2), aired: 0)
        ];

        var facts = NetworkReports.FactsOf(Context(Now, show, [], history: history), Document(show, Now));

        Assert.Equal([300, 120.5], facts.Waits);
    }

    [Fact]
    public void A_show_brings_its_landing_and_whether_its_latest_season_dropped_at_once()
    {
        var show = Show(ShowStatus.Ended);
        var landing = Landed(LandingVerdicts.Sticks);
        var document = Document(show, Now) with { Landing = landing, Tags = [new ShowTag(ShowTags.DropsAtOnce, "Drops at once", "")] };

        var dropped = NetworkReports.FactsOf(Context(Now, show, []), document);
        var weekly = NetworkReports.FactsOf(Context(Now, show, []), Document(show, Now));

        Assert.Equal((landing, true, 0, 0), (dropped.Landing, dropped.DropsAtOnce, dropped.Decided, dropped.Renewed));
        Assert.Equal((null, false), (weekly.Landing, weekly.DropsAtOnce));
        Assert.Empty(dropped.Waits);
    }

    [Fact]
    public void A_network_needs_five_shows_for_a_card_and_the_catalogs_baseline_comes_last_over_every_show()
    {
        List<NetworkShowFacts> shows =
        [
            .. Enumerable.Range(0, NetworkReports.MinShows).Select(_ => Facts("HBO")),
            .. Enumerable.Range(0, NetworkReports.MinShows - 1).Select(_ => Facts("Netflix")),
            Facts(null),
            Facts("  ")
        ];

        var reports = NetworkReports.Reports(shows, Computed);

        Assert.Equal([("HBO", 5), (NetworkReports.Catalog, 11)], reports.Select(r => (r.Network, r.Shows)));
        Assert.All(reports, r => Assert.Equal(Computed, r.ComputedAtUtc));
    }

    [Fact]
    public void A_networks_name_in_another_case_or_with_spaces_around_it_is_the_same_network_under_the_first_spelling()
    {
        List<NetworkShowFacts> shows = [Facts(" hbo "), Facts("HBO"), Facts("Hbo"), Facts("HBO  "), Facts("hBO")];

        var reports = NetworkReports.Reports(shows, Computed);

        Assert.Equal([("hbo", 5), ("*", 5)], reports.Select(r => (r.Network, r.Shows)));
    }

    [Fact]
    public void A_catalog_with_no_shows_still_has_its_baseline()
    {
        var baseline = Assert.Single(NetworkReports.Reports([], Computed));

        Assert.Equal(("*", 0, 0, null, null, null, null, 0, 0.0),
            (baseline.Network, baseline.Shows, baseline.Ended, baseline.AverageRating, baseline.Endings, baseline.Renewals,
                baseline.MedianWaitDays, baseline.Waits, baseline.DropsAtOnce));
    }

    [Fact]
    public void A_card_counts_its_shows_ratings_endings_renewals_waits_and_drops()
    {
        List<NetworkShowFacts> facts =
        [
            Facts("HBO", 9.0, 10, ended: true, Landed(LandingVerdicts.Sticks, 9.5), dropsAtOnce: true, decided: 3, renewed: 2, waits: [300, 400], title: "Sticks"),
            Facts("HBO", 9.0, 90, decided: 1, renewed: 1, waits: [200], title: "Running"),
            Facts("HBO", 8.0, ended: true, landing: Landed(LandingVerdicts.GreatFinale, 9.8), title: "Great finale"),
            Facts("HBO", 7.0, ended: true, landing: Landed(LandingVerdicts.Fizzles, 5.0), title: "Fizzles"),
            Facts("HBO", null, ended: true, landing: Landed(LandingVerdicts.AsItRan), title: "Unrated"),
            Facts("HBO", 6.5, ended: true, landing: Landed(LandingVerdicts.WeakerLastSeason), title: "Weaker"),
            Facts("HBO", 8.6, ended: true, landing: Landed(LandingVerdicts.FinaleLetsDown), title: "Let down")
        ];

        var report = NetworkReports.ReportOf("HBO", facts, Computed);

        Assert.Equal((7, 6), (report.Shows, report.Ended));
        // 48.1 over the six rated shows, to two decimals.
        Assert.Equal(8.02, report.AverageRating);
        Assert.Equal(new NetworkEndings(Judged: 6, Sticks: 2, AsItRan: 1, Weaker: 2, Fizzles: 1), report.Endings);
        Assert.Equal(new NetworkRenewals(Decided: 4, Renewed: 3), report.Renewals);
        Assert.Equal((300, 3), (report.MedianWaitDays, report.Waits));
        // One show of seven.
        Assert.Equal(0.14, report.DropsAtOnce);
        // Its three best rated, the more popular of two rated alike first.
        Assert.Equal([("Running", 9.0), ("Sticks", 9.0), ("Let down", 8.6)], report.Best.Select(s => (s.Title, s.Rating)));
        // Named as great endings: the ones that stick the landing, as the discovery list has it, with the finale's
        // rating. A great finale after a weak last season counts above (2 end strongly) but isn't named here.
        Assert.Equal([("Sticks", 9.5)], report.GreatEndings.Select(s => (s.Title, s.Rating)));
    }

    [Fact]
    public void The_baseline_has_the_figures_but_names_no_shows()
    {
        List<NetworkShowFacts> facts =
        [
            .. Enumerable.Range(0, 5).Select(_ => Facts("HBO", 9.0, ended: true, landing: Landed(LandingVerdicts.Sticks, 9.5)))
        ];

        var reports = NetworkReports.Reports(facts, Computed);

        Assert.Equal([3, 0], reports.Select(r => r.Best.Count));
        Assert.Equal([3, 0], reports.Select(r => r.GreatEndings.Count));
        Assert.Equal([9.0, 9.0], reports.Select(r => r.AverageRating));
        Assert.Equal([5, 5], reports.Select(r => r.Endings!.Sticks));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Endings_renewals_and_the_median_wait_each_need_three_behind_them(int count, bool shown)
    {
        var facts = Enumerable.Range(0, count)
            .Select(i => Facts("HBO", ended: true, landing: Landed(LandingVerdicts.AsItRan), decided: 1, renewed: 0, waits: [100 * (i + 1)]))
            .ToList();

        var report = NetworkReports.ReportOf("HBO", facts, Computed);

        Assert.Equal((shown, shown, shown), (report.Endings is not null, report.Renewals is not null, report.MedianWaitDays is not null));
        // The count of waits is given either way.
        Assert.Equal(count, report.Waits);
    }

    [Fact]
    public void The_median_of_an_even_number_of_waits_is_the_mean_of_the_middle_two()
    {
        var report = NetworkReports.ReportOf("HBO", [Facts("HBO", waits: [400, 100, 300, 200])], Computed);

        Assert.Equal(250, report.MedianWaitDays);
    }
}
