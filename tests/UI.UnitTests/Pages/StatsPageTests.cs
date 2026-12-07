using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Stats: a member's totals from Tracking, and under them their taste from Analytics (how they rate against
/// TVmaze, by genre, by month, and what they finish), which the totals do without when it can't be read.
/// </summary>
public class StatsPageTests : PageTests
{
    private const string StatsPath = "tracking/api/v1/stats";
    private const string TastePath = "analytics/api/v1/me/taste";
    private const string OutlookPath = "analytics/api/v1/me/finish-outlook";

    private static readonly Guid Severance = Guid.NewGuid(), TheBear = Guid.NewGuid();

    private static readonly Stats Totals = new(410, 3000, 23, 7, [], []);

    private static readonly Taste NoTaste = new(null, [], [], new TasteProgress(0, 0, 0, []));

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<StatsPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page as a member finds it once both their totals and their taste are in.
    /// </summary>
    private IRenderedComponent<StatsPage> Open(Taste taste, Stats? stats = null)
    {
        SignIn();
        Service.Get(StatsPath, stats ?? Totals);
        Service.Get(TastePath, taste);
        var cut = Render<StatsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Your taste", cut.Markup));
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_to_sign_in()
    {
        var cut = Render<StatsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see this.", cut.Markup));
        Assert.Empty(cut.FindAll(".stat-tiles"));
    }

    [Fact]
    public void The_totals_are_time_episodes_and_shows_followed_and_completed()
    {
        var cut = Open(NoTaste);

        Assert.Equal(["2 days 2 h", "410", "23", "7"], Texts(cut, ".stat-value"));
        Assert.Equal(["watched", "episodes", "shows followed", "shows completed"], Texts(cut, ".stat > .muted"));
        // Nothing to list: no empty headings.
        Assert.Equal(["Your taste"], Texts(cut, "h2"));
    }

    [Fact]
    public void Top_genres_and_each_year_are_listed_as_given()
    {
        var cut = Open(NoTaste, Totals with
        {
            TopGenres = [new GenreCount("Drama", 200), new GenreCount("Comedy", 50)],
            Years = [new YearStats(2025, 300, 13500, 9), new YearStats(2024, 110, 45, 4)]
        });

        Assert.Equal(["Top genres", "Year in review", "Your taste"], Texts(cut, "h2"));
        Assert.Equal(["Drama 200", "Comedy 50"], Texts(cut, "ul.bars li"));
        Assert.Equal(["2025 300 9 days 9 h 9", "2024 110 45 min 4"], Texts(cut, "table tbody tr"));
    }

    [Theory]
    [InlineData("kinder", 1.2, "Generous rater", "Across 14 ratings, your stars (doubled to TVmaze's 0-10) are 1.2 points above TVmaze's on average.")]
    [InlineData("harsher", -0.8, "Tough critic", "Across 14 ratings, your stars (doubled to TVmaze's 0-10) are 0.8 points below TVmaze's on average.")]
    [InlineData("in line", 0.1, "In line with TVmaze", "Across 14 ratings, your stars (doubled to TVmaze's 0-10) land close to TVmaze's.")]
    public void How_a_member_rates_against_tvmaze_is_named_and_put_in_a_sentence(string label, double difference, string name, string sentence)
    {
        var cut = Open(NoTaste with { Bias = new RatingBias(14, difference, label, [], []) });

        var bias = cut.Find(".tag").ParentElement!;
        Assert.Equal($"{name} {sentence}", Text(bias));
        Assert.DoesNotContain("Rate a few more shows", cut.Markup);
        Assert.Empty(cut.FindAll(".taste-compare"));
    }

    [Fact]
    public void The_shows_rated_furthest_from_tvmaze_are_listed_each_way()
    {
        var cut = Open(NoTaste with
        {
            Bias = new RatingBias(14, 1.2, "kinder", [new BiasShow(Severance, "Severance", null, 5, 6.1)], [new BiasShow(TheBear, "The Bear", null, 2, 8.5)])
        });

        Assert.Equal(["You liked more than TVmaze Severance ★ 5 vs 6.1", "You liked less than TVmaze The Bear ★ 2 vs 8.5"], Texts(cut, ".taste-compare > div"));
        Assert.Equal([$"shows/{Severance}", $"shows/{TheBear}"], cut.FindAll(".taste-compare a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void With_too_few_ratings_to_compare_it_asks_for_more_and_leaves_the_rest_out()
    {
        var cut = Open(NoTaste with { Months = [new MonthWatch(2026, 1, 0, 0)] });

        Assert.Contains("Rate a few more shows or episodes to see how your taste compares with TVmaze's.", cut.Markup);
        // Months with nothing watched in any of them aren't charted.
        Assert.Empty(cut.FindAll("h3"));
    }

    [Fact]
    public void Genres_come_with_the_average_stars_and_how_many_were_rated()
    {
        var cut = Open(NoTaste with { Genres = [new GenreTaste("Thriller", 6, 4.5, 7.9), new GenreTaste("Comedy", 11, 3.2, null)] });

        Assert.Equal(["Genres you rate highest"], Texts(cut, "h3"));
        Assert.Equal(["Thriller ★ 4.5 (6)", "Comedy ★ 3.2 (11)"], Texts(cut, "ul.bars.wide-values li"));
    }

    [Fact]
    public void Each_of_the_last_months_says_its_episodes_and_time()
    {
        var cut = Open(NoTaste with { Months = [new MonthWatch(2025, 12, 0, 0), new MonthWatch(2026, 1, 12, 540), new MonthWatch(2026, 2, 2, 45)] });

        Assert.Equal(["The last 12 months"], Texts(cut, "h3"));
        Assert.Equal(["Dec 2025: 0 episodes, 0 min", "Jan 2026: 12 episodes, 9 h", "Feb 2026: 2 episodes, 45 min"],
            cut.FindAll("[aria-label='Time watched per month'] .column").Select(c => c.GetAttribute("title")));
        Assert.Equal(["D", "J", "F"], Texts(cut, ".column-label"));
    }

    [Fact]
    public void Shows_caught_up_on_being_watched_and_dropped_are_counted_with_the_dropped_ones_to_pick_up()
    {
        // An hour over, so the days don't tip while the test runs.
        var lastWatched = DateTime.UtcNow.AddDays(-40).AddHours(-1);

        var cut = Open(NoTaste with { Progress = new TasteProgress(6, 4, 2, [new ProgressShow(TheBear, "The Bear", null, 3, 10, lastWatched)]) });

        Assert.Equal(["Finished, watching, dropped"], Texts(cut, "h3"));
        Assert.Equal(["6", "4", "2"], Texts(cut, "h3 + .stat-tiles .stat-value"));
        Assert.Equal(["caught up", "watching", "dropped (nothing for 30+ days)"], Texts(cut, "h3 + .stat-tiles .stat > .muted"));
        Assert.Contains("Pick one back up?", cut.Markup);
        var dropped = cut.Find("ul.shared-cast li");
        Assert.Equal("The Bear 3 of 10 episodes · last watched 40 days ago", Text(dropped));
        Assert.Equal($"shows/{TheBear}", dropped.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public void With_nothing_dropped_lately_theres_nothing_to_pick_back_up()
    {
        var cut = Open(NoTaste with { Progress = new TasteProgress(6, 4, 0, []) });

        Assert.Equal(["6", "4", "0"], Texts(cut, "h3 + .stat-tiles .stat-value"));
        Assert.DoesNotContain("Pick one back up?", cut.Markup);
    }

    [Fact]
    public void Whether_a_member_will_finish_their_shows_is_there_only_with_forecasts_on()
    {
        var outlook = new FinishOutlook(Severance, "Severance", null, 12, 19, 350, "on-track", new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), 3.5,
            new DateOnly(2027, 3, 4), null, null);
        Service.Get(OutlookPath, new[] { outlook });
        FlagsOn.Add(FeatureFlags.Forecasts);

        var cut = Open(NoTaste);

        cut.WaitForAssertion(() => Assert.Equal(["Will you finish them?"], Texts(cut, "h3")));
        var row = cut.Find("ul.finish-list li");
        Assert.Equal($"shows/{Severance}", row.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("On track", row.TextContent);
        Assert.Contains("12 of 19 episodes · 6 h left", Text(row));
        Assert.Contains("At 3.5 episodes a week, you'd finish what's aired by 4 March 2027.", row.TextContent);
    }

    [Fact]
    public void With_forecasts_off_the_outlooks_arent_shown()
    {
        Service.Get(OutlookPath, new[]
        {
            new FinishOutlook(Severance, "Severance", null, 12, 19, 350, "stalled", new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), 0, null, null, null)
        });

        var cut = Open(NoTaste);

        Assert.Empty(cut.FindAll("ul.finish-list"));
        Assert.DoesNotContain("Will you finish them?", cut.Markup);
    }

    [Fact]
    public void The_year_in_tv_is_linked_while_its_flag_is_on()
    {
        FlagsOn.Add(FeatureFlags.YearInTv);

        var cut = Open(NoTaste);

        cut.WaitForAssertion(() => Assert.Equal("year", cut.Find(".tool-links a").GetAttribute("href")));
        Assert.Contains("Your year in TV", cut.Find(".tool-links a").TextContent);
    }

    [Fact]
    public void With_its_flag_off_the_year_in_tv_isnt_linked()
    {
        var cut = Open(NoTaste);

        Assert.Empty(cut.FindAll("a[href=year]"));
    }

    [Fact]
    public void The_totals_are_shown_without_the_taste_when_that_cant_be_read()
    {
        SignIn();
        Service.Get(StatsPath, Totals);
        Service.Fails(HttpMethod.Get, TastePath);

        var cut = Render<StatsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["2 days 2 h", "410", "23", "7"], Texts(cut, ".stat-value")));
        cut.WaitForAssertion(() => Assert.Contains("GET analytics/api/v1/me/taste", Service.Calls));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.DoesNotContain("Your taste", cut.Markup);
    }

    [Fact]
    public void Totals_that_cant_be_read_say_so_and_can_be_tried_again()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, StatsPath);
        var cut = Render<StatsPage>();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".stat-tiles"));

        Service.Get(StatsPath, Totals);
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["2 days 2 h", "410", "23", "7"], Texts(cut, ".stat-value")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Totals_that_cant_be_read_show_the_error_without_still_loading()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, StatsPath);

        var cut = Render<StatsPage>();

        cut.WaitForElement("[role=alert]");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
    }

    [Fact]
    public void One_of_each_is_said_in_the_singular()
    {
        var cut = Open(NoTaste, new Stats(1, 45, 1, 1, [], []));

        Assert.Contains(">episode<", cut.Markup);
        Assert.Contains(">show followed<", cut.Markup);
        Assert.Contains(">show completed<", cut.Markup);
    }

    [Fact]
    public void Genres_with_nothing_watched_are_listed_without_a_bar()
    {
        var cut = Open(NoTaste, Totals with { TopGenres = [new GenreCount("Drama", 0), new GenreCount("Comedy", 0)] });

        Assert.Contains("Drama", cut.Markup);
        Assert.Contains("width:0%", cut.Markup);
    }
}
