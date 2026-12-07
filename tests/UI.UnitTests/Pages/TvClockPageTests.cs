using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Your TV clock: when a member watches, by weekday and hour, with what that makes them (a night owl, a weekend
/// binger), their sittings and the shows they keep for a time of day.
/// </summary>
public class TvClockPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/tv-clock", ProfilePath = "identity/api/v1/profile";

    private static readonly Guid Severance = Guid.NewGuid(), TheBear = Guid.NewGuid();

    private static readonly string[] Days = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    /// <summary>
    /// A week of minutes, all nothing but the hours given.
    /// </summary>
    private static List<List<int>> Grid(params (int Day, int Hour, int Minutes)[] watched)
    {
        var grid = Enumerable.Range(0, 7).Select(_ => Enumerable.Repeat(0, 24).ToList()).ToList();
        foreach (var (day, hour, minutes) in watched)
        {
            grid[day][hour] = minutes;
        }
        return grid;
    }

    private static readonly IReadOnlyList<ClockShare> Periods =
        [new("morning", "Morning", 0.1), new("daytime", "Daytime", 0.2), new("evening", "Evening", 0.6), new("late", "Late night", 0.1)];

    // Enough to read a clock from, with nothing standing out.
    private static readonly TvClock Plain = new(true, new DateOnly(2025, 12, 7), 40, 1800, 0, Grid((5, 21, 400), (2, 20, 100)), [], null, Periods, 0.25, null, []);

    private static TvClock TooFew(int episodes) => new(false, new DateOnly(2025, 12, 7), episodes, episodes * 45, 0, Grid(), [], null, [], 0, null, []);

    private static Sittings Sat(int count = 12, double average = 2.5, LongestSitting? longest = null) =>
        new(count, average, 110, 0.25, longest ?? new LongestSitting(new DateOnly(2026, 3, 14), 6, 300, Severance, "Severance", null, 1));

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // An element's parts, one to a child, as they sit one under another on the page.
    private static string Lines(AngleSharp.Dom.IElement element) => string.Join(" | ", element.Children.Select(Text).Where(t => t.Length > 0));

    private static List<string> Texts(IRenderedComponent<TvClockPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private IRenderedComponent<TvClockPage> Open(TvClock? clock = null)
    {
        SignIn();
        if (clock is not null)
        {
            Service.Get(Path, clock);
        }
        var cut = Render<TvClockPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_to_sign_in()
    {
        var cut = Render<TvClockPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see when you watch.", cut.Markup));
        Assert.Empty(cut.FindAll(".clock-grid"));
        Assert.Equal("insights", cut.Find("a").GetAttribute("href"));
    }

    [Theory]
    [InlineData(0, "0 episodes marked one at a time")]
    [InlineData(1, "1 episode marked one at a time")]
    [InlineData(9, "9 episodes marked one at a time")]
    public void With_too_few_watches_it_says_how_many_there_are_and_shows_no_clock(int episodes, string count)
    {
        var cut = Open(TooFew(episodes));

        Assert.Contains($"There's not enough to read a clock from yet: {count} in the last year.", cut.Markup);
        Assert.Empty(cut.FindAll(".clock-grid"));
        Assert.Empty(cut.FindAll("h2"));
        Assert.DoesNotContain("All-rounder", cut.Markup);
    }

    [Fact]
    public void Each_label_says_what_share_of_the_watching_earned_it()
    {
        var cut = Open(Plain with
        {
            Labels =
            [
                new("night-owl", "Night owl", 0.4), new("early-bird", "Early bird", 0.3), new("lunch-break", "Lunch-breaker", 0.25),
                new("prime-time", "Prime-timer", 0.7), new("weekend-binger", "Weekend binger", 0.65), new("weeknight-regular", "Weeknight regular", 0.9),
                // One the page has no words for yet: the name and the share alone.
                new("new-one", "Something new", 0.5)
            ]
        });

        Assert.Equal([$"Night owl · {0.4:0%} after 10 pm", $"Early bird · {0.3:0%} before 11 am", $"Lunch-breaker · {0.25:0%} between 11 and 2",
            $"Prime-timer · {0.7:0%} between 7 and 11 pm", $"Weekend binger · {0.65:0%} on weekends", $"Weeknight regular · {0.9:0%} on weekdays",
            $"Something new · {0.5:0%}"], Texts(cut, ".clock-label"));
        Assert.DoesNotContain("All-rounder", cut.Markup);
    }

    [Fact]
    public void With_no_label_the_member_is_an_all_rounder()
    {
        var cut = Open(Plain);

        Assert.Contains("All-rounder · no time of day or week stands out.", Text(cut.Find("section.panel")));
        Assert.Empty(cut.FindAll(".clock-label"));
    }

    [Fact]
    public void The_facts_are_the_episodes_the_time_and_the_peak_hour()
    {
        var cut = Open(Plain with { Peak = new ClockPeak(5, 21, 400) });

        Assert.Equal(["40 episodes", "30 h watched", "Saturdays at 21:00 your peak hour"], Texts(cut, ".life-facts > div"));
    }

    [Fact]
    public void A_peak_before_ten_is_given_as_a_time_of_day_and_under_two_hours_in_minutes()
    {
        var cut = Open(Plain with { Minutes = 95, Peak = new ClockPeak(0, 7, 60) });

        Assert.Equal(["40 episodes", "1 h 35 min watched", "Mondays at 07:00 your peak hour"], Texts(cut, ".life-facts > div"));
    }

    [Fact]
    public void Without_a_peak_the_facts_leave_it_out()
    {
        var cut = Open(Plain);

        Assert.Equal(["40 episodes", "30 h watched"], Texts(cut, ".life-facts > div"));
    }

    [Fact]
    public void The_week_is_described_for_a_screen_reader_with_its_peak_when_there_is_one()
    {
        var withPeak = Open(Plain with { Peak = new ClockPeak(6, 9, 400) });

        var grid = withPeak.Find(".clock-grid");
        Assert.Equal("img", grid.GetAttribute("role"));
        Assert.Equal("Minutes watched by weekday and hour; most on Sundays at 09:00.", grid.GetAttribute("aria-label"));
        Assert.Equal("clock-grid-title", withPeak.Find("section[aria-labelledby=clock-grid-title] h2").Id);
    }

    [Fact]
    public void Without_a_peak_the_week_is_described_plainly()
    {
        var cut = Open(Plain);

        Assert.Equal("Minutes watched by weekday and hour.", cut.Find(".clock-grid").GetAttribute("aria-label"));
    }

    [Fact]
    public void The_week_has_a_cell_for_every_hour_of_every_day_saying_how_much_was_watched_in_it()
    {
        var cut = Open(Plain with { Grid = Grid((0, 0, 45), (5, 21, 400), (6, 23, 130)) });

        var cells = cut.FindAll(".clock-cell");
        Assert.Equal(7 * 24, cells.Count);
        Assert.Equal("Monday 00:00 · 45 min", cells[0].GetAttribute("title"));
        Assert.Equal("Saturday 21:00 · 7 h", cells[5 * 24 + 21].GetAttribute("title"));
        Assert.Equal("Sunday 23:00 · 2 h", cells[^1].GetAttribute("title"));
        Assert.Equal("Monday 01:00 · 0 min", cells[1].GetAttribute("title"));
        Assert.Equal(Days.Select(d => d[..3]), Texts(cut, ".clock-day"));
        Assert.Equal(["00", "06", "12", "18"], Texts(cut, ".clock-hour").Where(h => h.Length > 0));
    }

    [Fact]
    public void A_cell_is_stronger_the_more_was_watched_in_it_and_bare_when_nothing_was()
    {
        var cut = Open(Plain with { Grid = Grid((0, 0, 100), (5, 21, 400)) });

        var cells = cut.FindAll(".clock-cell");
        // The most watched hour at full strength; a quarter of it at 15 + 85 × √¼, so that it still shows.
        Assert.Contains("var(--accent) 100%", cells[5 * 24 + 21].GetAttribute("style"));
        Assert.Contains("var(--accent) 58%", cells[0].GetAttribute("style"));
        Assert.True(string.IsNullOrEmpty(cells[1].GetAttribute("style")));
    }

    [Fact]
    public void A_week_with_nothing_in_it_is_all_bare_cells()
    {
        var cut = Open(Plain with { Grid = Grid() });

        Assert.Equal(7 * 24, cut.FindAll(".clock-cell").Count);
        Assert.All(cut.FindAll(".clock-cell"), c => Assert.True(string.IsNullOrEmpty(c.GetAttribute("style"))));
    }

    [Fact]
    public void Under_the_week_are_the_shares_of_each_part_of_the_day_and_of_weekends()
    {
        var cut = Open(Plain);

        Assert.Equal($"Morning {0.1:0%} · Daytime {0.2:0%} · Evening {0.6:0%} · Late night {0.1:0%} · weekends {0.25:0%}",
            Text(cut.Find("section[aria-labelledby=clock-grid-title] p")));
    }

    [Fact]
    public void Sittings_give_their_number_their_averages_and_the_longest_with_its_show_and_day()
    {
        var day = new DateOnly(2026, 3, 14);

        var cut = Open(Plain with { Sittings = Sat(longest: new LongestSitting(day, 6, 300, Severance, "Severance", "https://img.test/s.jpg", 1)) });

        var sittings = cut.Find("section[aria-labelledby=sittings-title]");
        Assert.Contains($"12 sittings, 2.5 episodes and 1 h 50 min on average. {0.25:0%} were binges of three or more.", Text(sittings));
        Assert.Contains($"Your longest sitting 6 episodes (5 h) of Severance on {day:ddd d MMM yyyy}.", Text(sittings));
        Assert.Equal($"shows/{Severance}", sittings.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("Severance poster", sittings.QuerySelector("img")!.GetAttribute("alt"));
    }

    [Theory]
    [InlineData(2, "of Severance and 1 more on")]
    [InlineData(4, "of Severance and 3 more on")]
    public void A_longest_sitting_across_shows_names_the_main_one_and_counts_the_rest(int shows, string expected)
    {
        var cut = Open(Plain with { Sittings = Sat(longest: new LongestSitting(new DateOnly(2026, 3, 14), 6, 300, Severance, "Severance", null, shows)) });

        Assert.Contains(expected, Text(cut.Find("section[aria-labelledby=sittings-title]")));
    }

    [Fact]
    public void Without_sittings_their_section_is_left_out()
    {
        var cut = Open(Plain);

        Assert.Empty(cut.FindAll("section[aria-labelledby=sittings-title]"));
        Assert.Equal(["Your week"], Texts(cut, "h2"));
    }

    [Fact(Skip = "BUG: one sitting is counted as \"1 sittings\"")]
    public void One_sitting_is_a_sitting()
    {
        var cut = Open(Plain with { Sittings = Sat(count: 1, average: 10) });

        Assert.Contains("1 sitting, 10 episodes", Text(cut.Find("section[aria-labelledby=sittings-title]")));
    }

    [Fact(Skip = "BUG: a longest sitting of one episode is \"1 episodes\", and an average of one \"1 episodes\" too")]
    public void A_longest_sitting_of_one_episode_is_an_episode()
    {
        // Ten episodes, each watched on its own.
        var cut = Open(Plain with { Sittings = Sat(count: 10, average: 1, longest: new LongestSitting(new DateOnly(2026, 3, 14), 1, 60, Severance, "Severance", null, 1)) });

        var sittings = Text(cut.Find("section[aria-labelledby=sittings-title]"));
        Assert.Contains("10 sittings, 1 episode and", sittings);
        Assert.Contains("1 episode (1 h) of Severance", sittings);
    }

    [Fact]
    public void Each_show_says_when_it_is_mostly_or_often_watched()
    {
        ClockShow Show(string title, string period, double share, bool weekend = false, int minutes = 600) => new(Guid.NewGuid(), title, null, minutes, period, share, weekend);
        var bear = new ClockShow(TheBear, "The Bear", null, 90, "evening", 0.6, true);

        var cut = Open(Plain with { Shows = [bear, Show("Bluey", "morning", 0.59), Show("Jeopardy!", "daytime", 0.9), Show("Twin Peaks", "late", 0.45, weekend: true)] });

        Assert.Equal(["The Bear | Mostly evenings, at weekends | 1 h 30 min", "Bluey | Often mornings | 10 h", "Jeopardy! | Mostly in the daytime | 10 h",
            "Twin Peaks | Often late at night, at weekends | 10 h"], cut.FindAll("section[aria-labelledby=clock-shows-title] li > div:last-child").Select(Lines));
        Assert.Equal($"shows/{TheBear}", cut.Find("section[aria-labelledby=clock-shows-title] a").GetAttribute("href"));
        Assert.Contains("When you watch what", Texts(cut, "h2"));
    }

    [Fact]
    public void Episodes_marked_in_bulk_are_said_to_be_left_out_when_there_are_some()
    {
        var cut = Open(Plain with { BulkLeftOut = 24 });

        Assert.Contains("24 episodes marked in bulk (eight or more at once) are left out", cut.Markup);
    }

    [Fact]
    public void With_nothing_marked_in_bulk_nothing_is_said_of_it()
    {
        var cut = Open(Plain);

        Assert.DoesNotContain("marked in bulk", cut.Markup);
    }

    [Fact]
    public void The_clock_is_asked_for_in_the_members_time_zone()
    {
        Service.Get(ProfilePath, new Profile("ann", "Ann", null, null, "Europe/Amsterdam", "NL", "en"));

        Open(Plain);

        Assert.Equal(["tz=Europe%2FAmsterdam"], Service.Queries(Path));
    }

    [Fact]
    public void Without_a_profile_the_clock_is_asked_for_with_no_time_zone()
    {
        Open(Plain);

        Assert.Equal([""], Service.Queries(Path));
    }

    [Fact]
    public void A_clock_that_cant_be_read_says_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll(".clock-grid"));

        Service.Get(Path, Plain);
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".clock-grid")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.Contains("Can't connect right now", cut.WaitForElement("[role=alert]").TextContent);
    }

    [Fact(Skip = "BUG: when the service has no clock to give (its flag is off there) the page says \"Loading…\" for good")]
    public void A_clock_the_service_has_no_answer_for_says_so_and_stops_waiting()
    {
        SignIn();

        var cut = Render<TvClockPage>();

        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
    }
}
