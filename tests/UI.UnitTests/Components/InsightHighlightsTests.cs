using Bunit;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's insights at a glance: a card for each finding worth knowing first, in the order they matter, each in
/// the tone of its news, and those that belong to a feature only while it is on.
/// </summary>
public class InsightHighlightsTests : PageTests
{
    private static readonly DateTimeOffset Soon = DateTimeOffset.UtcNow.AddDays(20).AddHours(2);

    private static readonly ShowInsights Bare = new(Guid.NewGuid(), "Yellowstone", DateTime.UtcNow, new RatingPair(8.4, null, 0), [], null, null, null, [],
        new RunFacts(3, 30, 1350, null, null, null), null, [], null, null, null, null, null);

    private static EpisodePatterns Patterns(FinaleStats? finales = null, Consistency? consistency = null, Arc? arc = null) => new(finales, [], consistency, arc);

    public InsightHighlightsTests()
    {
        FlagsOn.Add(FeatureFlags.SeasonVerdict);
        FlagsOn.Add(FeatureFlags.WorthIt);
        FlagsOn.Add(FeatureFlags.GetsGood);
        FlagsOn.Add(FeatureFlags.Endings);
        FlagsOn.Add(FeatureFlags.Forecasts);
    }

    /// <summary>
    /// The cards once <paramref name="count"/> of them are there (those of a feature wait for its flag), each as
    /// its kicker, headline and line under it.
    /// </summary>
    private List<string> Cards(ShowInsights insights, int count = 1) => Texts(Open(insights, count), ".highlight");

    private IRenderedComponent<InsightHighlights> Open(ShowInsights insights, int count)
    {
        var cut = Render<InsightHighlights>(p => p.Add(h => h.Insights, insights));
        cut.WaitForAssertion(() => Assert.Equal(count, cut.FindAll(".highlight").Count));
        return cut;
    }

    private string Tone(ShowInsights insights)
    {
        var cut = Render<InsightHighlights>(p => p.Add(h => h.Insights, insights));
        return cut.WaitForElement(".highlight").ClassName!.Replace("highlight", "", StringComparison.Ordinal).Trim();
    }

    [Fact]
    public void With_nothing_worth_saying_there_are_no_highlights()
    {
        var cut = Render<InsightHighlights>(p => p.Add(h => h.Insights, Bare));

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void A_season_that_just_ended_comes_first_with_how_it_did()
    {
        var insights = Bare with
        {
            SeasonVerdict = new SeasonVerdict(5, DateTime.UtcNow.AddDays(-3), 8.6, SeasonVerdicts.BestYet, 8.1, FinaleVerdicts.Strong, 20, 12),
            WorthIt = new WorthIt(82, "worth-it", 8.4, 0.8, [], 1200, false)
        };

        Assert.Equal(
        [
            "Season 5 just ended Its best season yet Rated 8.6 · others 8.1 · finale a high point · 12 of 20 here finished it",
            "Worth it? 82 · Worth it Rated 8.4 · 20 h to watch"
        ], Cards(insights, 2));
        Assert.Equal("tone-good", Tone(insights));
    }

    [Fact]
    public void Worth_it_gives_its_score_and_the_reason_that_weighs_most_either_way()
    {
        var insights = Bare with
        {
            WorthIt = new WorthIt(41, "mixed", 7.2, 0.4,
                [new WorthItFactor("ending", 0.3, "Sticks the landing"), new WorthItFactor("length", -0.9, "A long haul: 140 hours")], 8400, true)
        };

        Assert.Equal(["Worth it? 41 · Mixed A long haul: 140 hours"], Cards(insights));
        Assert.Equal("tone-warn", Tone(insights));
    }

    [Fact]
    public void A_show_that_takes_a_while_says_where_it_gets_good_and_how_long_that_is()
    {
        var insights = Bare with { GetsGood = new GetsGood(false, 7.1, 8.4, new GetsGoodTurn(Guid.NewGuid(), 1, 4, "The Turn", 3, 180, 7.1, 8.4)) };

        Assert.Equal(["Gets good At S01E04 3 h in · rated 7.1 → 8.4"], Cards(insights));
        Assert.Equal("tone-info", Tone(insights));
    }

    [Fact]
    public void A_show_good_from_the_start_says_so()
    {
        var insights = Bare with { GetsGood = new GetsGood(true, 8.2, 8.3, null) };

        Assert.Equal(["Gets good From episode 1 Opens at 8.2, as good as what follows"], Cards(insights));
        Assert.Equal("tone-good", Tone(insights));
    }

    [Theory]
    [InlineData("sticks", "Sticks the landing", "good")]
    [InlineData("great-finale", "Great finale, weaker last season", "good")]
    [InlineData("fizzles", "Fizzles out", "bad")]
    [InlineData("finale-lets-down", "The finale lets it down", "bad")]
    [InlineData("weaker-last-season", "Weaker last season", "warn")]
    [InlineData("as-it-ran", "Ends as it ran", "info")]
    public void The_ending_is_a_verdict_with_the_finale_against_a_typical_episode(string verdict, string headline, string tone)
    {
        var insights = Bare with { Landing = new Landing(verdict, 9.1, 8.2, 0.9, null, 0) };

        Assert.Equal([$"The ending {headline} Finale 9.1 · typical episode 8.2"], Cards(insights));
        Assert.Equal($"tone-{tone}", Tone(insights));
    }

    [Fact]
    public void A_season_with_a_date_says_how_far_off_it_is_and_what_there_is_to_catch_up_on()
    {
        var insights = Bare with { NextPremiere = new Premiere(4, Soon, 400, 12, 540) };

        Assert.Equal([$"Season 4 In 20 days {Soon:d MMM yyyy} · catch up: 12 episodes, 9 h"], Cards(insights));
    }

    [Fact]
    public void One_episode_to_catch_up_on_is_said_as_one()
    {
        var insights = Bare with { NextPremiere = new Premiere(4, Soon, 400, 1, 45) };

        Assert.Equal([$"Season 4 In 20 days {Soon:d MMM yyyy} · catch up: 1 episode, 45 min"], Cards(insights));
    }

    [Fact]
    public void A_season_with_a_date_needs_no_forecast_and_no_catching_up_goes_unsaid()
    {
        var insights = Bare with
        {
            NextPremiere = new Premiere(4, Soon, null, 0, 0),
            Outlook = new Outlook(null, null, new PremiereForecast(4, new DateOnly(2027, 3, 1), new DateOnly(2027, 1, 1), new DateOnly(2027, 6, 1), false, 3))
        };

        Assert.Equal([$"Season 4 In 20 days {Soon:d MMM yyyy}"], Cards(insights));
    }

    [Fact]
    public void Without_a_date_the_next_season_is_forecast_as_a_likely_month_within_a_range()
    {
        var (likely, earliest, latest) = (new DateOnly(2027, 3, 1), new DateOnly(2027, 1, 1), new DateOnly(2027, 6, 1));
        var insights = Bare with { Outlook = new Outlook(null, null, new PremiereForecast(4, likely, earliest, latest, false, 3)) };

        Assert.Equal([$"Season 4, likely {likely:MMM yyyy} {earliest:MMM yyyy} to {latest:MMM yyyy}"], Cards(insights));
        Assert.Equal("tone-info", Tone(insights));
    }

    [Fact]
    public void A_season_later_than_the_show_usually_takes_is_overdue()
    {
        var latest = new DateOnly(2026, 6, 1);
        var insights = Bare with { Outlook = new Outlook(null, null, new PremiereForecast(4, new DateOnly(2026, 3, 1), new DateOnly(2026, 1, 1), latest, true, 3)) };

        Assert.Equal([$"Season 4 Overdue Would usually have started by {latest:MMM yyyy}"], Cards(insights));
        Assert.Equal("tone-warn", Tone(insights));
    }

    [Fact]
    public void The_chance_of_another_season_is_the_share_of_comparable_seasons_that_got_one()
    {
        var insights = Bare with { Outlook = new Outlook(null, new RenewalOutlook(3, 0.64, 120, "network", 0.6), null) };

        Assert.Equal(["Coming back? 64% of 120 comparable seasons got another · a weak signal"], Cards(insights));
    }

    [Theory]
    [InlineData("steady", "Steady", "good")]
    [InlineData("rollercoaster", "Rollercoaster", "warn")]
    [InlineData("uneven", "Uneven", "info")]
    public void How_even_the_episodes_are_is_named_with_the_spread(string label, string headline, string tone)
    {
        var insights = Bare with { Patterns = Patterns(consistency: new Consistency(0.314, label)) };

        Assert.Equal([$"Episode to episode {headline} Rating spread 0.31"], Cards(insights));
        Assert.Equal($"tone-{tone}", Tone(insights));
    }

    [Fact]
    public void A_show_whose_latest_season_is_its_best_is_still_peaking()
    {
        var insights = Bare with { Patterns = Patterns(arc: new Arc(4, 9.0, null, true)) };

        Assert.Equal(["The arc Still peaking Season 4 is its best yet (9.0)"], Cards(insights));
        Assert.Equal("tone-good", Tone(insights));
    }

    [Fact]
    public void A_show_that_never_got_back_to_its_peak_says_from_when()
    {
        var insights = Bare with { Patterns = Patterns(arc: new Arc(2, 9.0, 3, false)) };

        Assert.Equal(["The arc Peaked in season 2 From season 3 on, it never got back there"], Cards(insights));
        Assert.Equal("tone-warn", Tone(insights));
    }

    [Fact]
    public void A_peak_the_show_held_up_after_is_no_news()
    {
        var cut = Render<InsightHighlights>(p => p.Add(h => h.Insights, Bare with { Patterns = Patterns(arc: new Arc(2, 9.0, null, false)) }));

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Finales_that_mostly_beat_their_seasons_are_big_finales()
    {
        var insights = Bare with { Patterns = Patterns(new FinaleStats(5, 4, 0.4)) };

        Assert.Equal(["Season finales Big finales 4 of 5 beat the rest of their season"], Cards(insights));
    }

    [Theory]
    // One season only, half of them, and by too little.
    [InlineData(1, 1, 0.9)]
    [InlineData(4, 2, 0.5)]
    [InlineData(5, 4, 0.1)]
    public void Finales_that_dont_stand_out_are_no_news(int seasons, int beat, double difference)
    {
        var cut = Render<InsightHighlights>(p => p.Add(h => h.Insights, Bare with { Patterns = Patterns(new FinaleStats(seasons, beat, difference)) }));

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void A_finding_of_a_feature_that_is_off_is_left_out()
    {
        FlagsOn.Remove(FeatureFlags.WorthIt);
        FlagsOn.Remove(FeatureFlags.Endings);
        var insights = Bare with
        {
            WorthIt = new WorthIt(82, "worth-it", 8.4, 0.8, [], 1200, false),
            Landing = new Landing("sticks", 9.1, 8.2, 0.9, null, 0),
            GetsGood = new GetsGood(true, 8.2, 8.3, null),
            Patterns = Patterns(arc: new Arc(4, 9.0, null, true))
        };

        Assert.Equal(["Gets good From episode 1 Opens at 8.2, as good as what follows", "The arc Still peaking Season 4 is its best yet (9.0)"], Cards(insights, 2));
    }

    [Fact]
    public void No_more_than_six_are_shown_the_ones_that_matter_most_first()
    {
        var insights = Bare with
        {
            SeasonVerdict = new SeasonVerdict(5, DateTime.UtcNow.AddDays(-3), 8.6, SeasonVerdicts.InLine, null, null, null, null),
            WorthIt = new WorthIt(82, "mostly", 8.4, 0.8, [], 1200, false),
            GetsGood = new GetsGood(true, 8.2, 8.3, null),
            Landing = new Landing("sticks", 9.1, 8.2, 0.9, null, 0),
            NextPremiere = new Premiere(6, Soon, null, 0, 0),
            Outlook = new Outlook(null, new RenewalOutlook(5, 0.64, 120, "network", 0.6), null),
            Patterns = Patterns(new FinaleStats(5, 4, 0.4), new Consistency(0.3, "steady"), new Arc(5, 9.0, null, true))
        };

        Assert.Equal(["Season 5 just ended", "Worth it?", "Gets good", "The ending", "Season 6", "Coming back?"], Texts(Open(insights, 6), ".highlight-kicker"));
    }
}
