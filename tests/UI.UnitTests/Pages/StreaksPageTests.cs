using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Streaks: the days and weeks in a row a member has watched something, the shows they keep up with as episodes
/// air, and what to watch by when to keep a run going.
/// </summary>
public class StreaksPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/streaks";

    private static readonly Guid Severance = Guid.NewGuid(), TheBear = Guid.NewGuid();

    private static readonly Streak None = new(0, 0, null, null, false);

    private static readonly Streaks Quiet = new(7, 0, None, None, [], [], null);

    /// <summary>
    /// Today as the page has it for a member with no time zone of their own. The page reads the real clock, so
    /// days are given from this one rather than as fixed dates.
    /// </summary>
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<StreaksPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private IRenderedComponent<StreaksPage> Open()
    {
        SignIn();
        var cut = Render<StreaksPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_to_sign_in()
    {
        var cut = Render<StreaksPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see your streaks.", cut.Markup));
        Assert.Empty(cut.FindAll(".stat-tiles"));
    }

    [Fact]
    public void Days_and_weeks_in_a_row_come_with_the_best_run_and_when_it_was()
    {
        Service.Get(Path, Quiet with
        {
            Days = new Streak(5, 12, new DateOnly(2025, 1, 3), new DateOnly(2025, 1, 14), false),
            Weeks = new Streak(3, 4, null, null, false)
        });

        var cut = Open();

        Assert.Equal(["5", "3"], Texts(cut, ".stat-value"));
        Assert.Equal(["days in a row", "weeks in a row"], Texts(cut, ".stat > .muted"));
        Assert.Equal(["Best: 12, 3 Jan 2025 to 14 Jan 2025", "Best: 4"], Texts(cut, ".stat > .small"));
    }

    [Fact]
    public void A_streak_that_ends_unless_something_is_watched_says_what_keeps_it()
    {
        Service.Get(Path, Quiet with
        {
            Days = new Streak(5, 12, new DateOnly(2025, 1, 3), new DateOnly(2025, 1, 14), true),
            Weeks = new Streak(3, 4, null, null, true)
        });

        var cut = Open();

        Assert.Equal(["Watch something today to keep it", "Watch something this week to keep it"], Texts(cut, ".stat > .small"));
    }

    [Fact]
    public void With_no_streak_ever_the_tiles_are_just_zero()
    {
        Service.Get(Path, Quiet);

        var cut = Open();

        Assert.Equal(["0", "0"], Texts(cut, ".stat-value"));
        Assert.Equal(["", ""], Texts(cut, ".stat > .small"));
        Assert.Empty(cut.FindAll("#due-title"));
        Assert.DoesNotContain("marked in bulk", cut.Markup);
    }

    [Fact]
    public void The_best_run_of_keeping_up_names_its_show()
    {
        Service.Get(Path, Quiet with { Best = new KeptUp(Severance, "Severance", null, 2, 14, 2, 10) });

        var cut = Open();

        var best = cut.FindAll(".stat")[2];
        Assert.Equal("14", Text(best.QuerySelector(".stat-value")!));
        Assert.Equal("episodes kept up in a row, your best: Severance", Text(best.QuerySelector(".muted")!));
        Assert.Equal($"shows/{Severance}", best.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public void An_episode_due_says_by_when_to_watch_it_and_the_run_it_keeps()
    {
        Service.Get(Path, Quiet with
        {
            Due =
            [
                new StreakDue(Severance, "Severance", null, 2, 5, Today, 7),
                new StreakDue(TheBear, "The Bear", null, 3, 1, Today.AddDays(1), 2),
                // Far enough off to be a date whatever today is.
                new StreakDue(TheBear, "The Bear", null, 3, 2, new DateOnly(2099, 3, 4), 2)
            ]
        });

        var cut = Open();

        Assert.Equal(
            ["S02E05 by today keeps your 7-episode run", "S03E01 by tomorrow keeps your 2-episode run", "S03E02 by Wed 4 Mar keeps your 2-episode run"],
            Texts(cut, "[aria-labelledby=due-title] li > div > .small"));
        Assert.Equal([$"shows/{Severance}", $"shows/{TheBear}", $"shows/{TheBear}"],
            cut.FindAll("[aria-labelledby=due-title] li a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_show_kept_up_with_says_how_many_in_a_row_and_its_best_when_that_was_longer()
    {
        Service.Get(Path, Quiet with
        {
            KeptUpDays = 5,
            KeptUp = [new KeptUp(Severance, "Severance", null, 4, 9, 3, 2), new KeptUp(TheBear, "The Bear", null, 6, 6, 4, 6)]
        });

        var cut = Open();

        Assert.Contains("you watch within 5 days of airing", cut.Find("[aria-labelledby=kept-title]").TextContent);
        Assert.Equal(["Severance", "The Bear"], Texts(cut, "[aria-labelledby=kept-title] li a"));
        Assert.Equal(["4 in a row, up to S03E02 · best 9", "6 in a row, up to S04E06"], Texts(cut, "[aria-labelledby=kept-title] li > div > .small"));
        Assert.DoesNotContain("None running right now.", cut.Markup);
    }

    [Fact]
    public void With_no_show_kept_up_with_it_says_how_to_start()
    {
        Service.Get(Path, Quiet);

        var cut = Open();

        Assert.Contains("None running right now.", cut.Find("[aria-labelledby=kept-title]").TextContent);
        Assert.Empty(cut.FindAll("[aria-labelledby=kept-title] li"));
    }

    [Fact]
    public void Episodes_marked_in_bulk_are_said_to_be_left_out()
    {
        Service.Get(Path, Quiet with { BulkLeftOut = 40 });

        var cut = Open();

        Assert.Contains("40 episodes marked in bulk (a back catalogue at once) aren't counted.", cut.Markup);
    }

    [Fact]
    public void Streaks_are_asked_for_in_the_members_time_zone()
    {
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "Africa/Johannesburg", "ZA", "en"));
        Service.Get(Path, Quiet);

        Open();

        Assert.Equal(["tz=Africa%2FJohannesburg"], Service.Queries(Path));
    }

    [Fact]
    public void Streaks_that_cant_be_read_say_so_and_can_be_tried_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".stat-tiles"));

        Service.Get(Path, Quiet with { Days = new Streak(2, 2, null, null, false) });
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["2", "0"], Texts(cut, ".stat-value")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Streaks_the_service_has_no_answer_for_say_so_and_stop_waiting()
    {
        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("Your streaks aren't available right now.", cut.Find("[role=alert]").TextContent));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void One_day_and_one_episode_are_said_in_the_singular()
    {
        Service.Get(Path, Quiet with { KeptUpDays = 1, BulkLeftOut = 1 });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("within a day of airing", cut.Markup));
        Assert.Contains("1 episode marked in bulk (a back catalogue at once) isn't counted.", cut.Markup);
    }
}
