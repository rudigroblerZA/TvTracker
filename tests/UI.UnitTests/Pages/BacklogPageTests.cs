using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Your backlog: the shows a member follows and hasn't started, grouped by what to do about each, with what the
/// whole list costs in time, and the dropped ones with whether to go back.
/// </summary>
public partial class BacklogPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/backlog";

    private static BacklogShow Show(string title, string verdict, int episodes = 10, int minutes = 600, int? cut = null, double value = 8.2,
        params string[] reasons) => new(Guid.NewGuid(), title, null, episodes, minutes, cut, value, verdict, reasons);

    private static Comeback Dropped(string title, string verdict, ComebackFrom? betterFrom = null) =>
        new(Guid.NewGuid(), title, null, 12, 30, DateTime.UtcNow.AddDays(-12).AddHours(-1), new ComebackEpisode(Guid.NewGuid(), 2, 3, "The One They Stopped At"),
            verdict, 7.1, 8.4, 18, 300, betterFrom, null, null);

    private static Backlog Of(IReadOnlyList<BacklogShow> shows, IReadOnlyList<Comeback>? dropped = null, int minutes = 3000, int perWeek = 0, int? weeks = null,
        int letGo = 0, int cutSaves = 0) => new(minutes, perWeek, weeks, letGo, cutSaves, shows, dropped ?? []);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    /// <summary>
    /// The page, opened by a member once their backlog is in or has failed.
    /// </summary>
    private IRenderedComponent<BacklogPage> Open()
    {
        SignIn();
        var cut = Render<BacklogPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Sorting your list…", cut.Markup));
        return cut;
    }

    private static List<string> Tiles(IRenderedComponent<BacklogPage> cut) => [.. cut.FindAll(".backlog-totals .stat").Select(s => $"{Text(s.Children[0])} {Text(s.Children[1])}")];

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_list()
    {
        Service.Get(Path, Of([Show("Severance", "start-next")]));

        var cut = Render<BacklogPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to triage the shows you mean to watch.", cut.Markup));
        Assert.Empty(cut.FindAll(".backlog-group"));
        Assert.DoesNotContain("Severance", cut.Markup);
    }

    [Fact]
    public void Shows_are_grouped_by_verdict_best_first_each_group_with_its_count_and_none_for_a_verdict_no_show_has()
    {
        Service.Get(Path, Of([Show("Lost", "ends-badly"), Show("Severance", "start-next"), Show("The Simpsons", "long"), Show("Andor", "start-next")]));

        var cut = Open();

        Assert.Equal(["Start next 2", "Long, but worth it 1", "Ends badly 1"], cut.FindAll(".backlog-group h2").Select(Text));
        var groups = cut.FindAll(".backlog-group");
        Assert.Equal(["Severance", "Andor"], groups[0].QuerySelectorAll("a.strong").Select(a => a.TextContent));
        Assert.Equal(["The Simpsons"], groups[1].QuerySelectorAll("a.strong").Select(a => a.TextContent));
        Assert.Contains("The essential cut gets you the best of it in less time.", groups[1].TextContent);
        Assert.Contains("the ending lets it down", groups[2].TextContent);
    }

    [Fact]
    public void A_show_says_how_long_it_is_why_it_is_where_it_is_and_what_it_is_worth_and_links_to_itself()
    {
        var show = Show("Severance", "start-next", episodes: 19, minutes: 900, value: 8.74, reasons: ["Rated 8.7", "Your kind of show"]);
        Service.Get(Path, Of([show]));

        var cut = Open();

        var row = cut.Find(".backlog-list > li");
        Assert.Equal("19 episodes · 15 h", Text(row.QuerySelector(".backlog-body > .muted")!));
        Assert.Equal(["Rated 8.7", "Your kind of show"], row.QuerySelectorAll(".backlog-reasons li").Select(l => l.TextContent));
        Assert.Equal("8.7", row.QuerySelector(".rating-pill")!.TextContent);
        Assert.All(row.QuerySelectorAll("a"), a => Assert.Equal($"shows/{show.ShowId}", a.GetAttribute("href")));
    }

    [Fact]
    public void A_show_with_an_essential_cut_links_to_it_with_its_length_and_one_episode_is_not_episodes()
    {
        var epic = Show("The Simpsons", "long", episodes: 750, minutes: 16500, cut: 5400);
        Service.Get(Path, Of([epic, Show("Threads", "worth-it", episodes: 1, minutes: 112)]));

        var cut = Open();

        var lengths = cut.FindAll(".backlog-body > .muted").Select(Text).ToList();
        Assert.Equal(["1 episode · 1 h 52 min", "750 episodes · 275 h · essential cut: 90 h"], lengths);
        var link = Assert.Single(cut.FindAll("a"), a => a.TextContent.StartsWith("essential cut", StringComparison.Ordinal));
        Assert.Equal($"shows/{epic.ShowId}/essential-cut", link.GetAttribute("href"));
    }

    [Fact]
    public void The_totals_say_the_hours_waiting_how_long_to_clear_them_at_the_members_pace_and_what_letting_go_and_cutting_save()
    {
        Service.Get(Path, Of([Show("Severance", "start-next")], minutes: 3000, perWeek: 480, weeks: 6, letGo: 600, cutSaves: 240));

        var cut = Open();

        Assert.Equal(["50 h on your list", "6 weeks to clear at your 8 h a week", "10 h saved by letting go", "4 h saved by essential cuts"], Tiles(cut));
    }

    [Fact]
    public void Without_a_pace_or_anything_saved_the_totals_are_the_hours_alone()
    {
        Service.Get(Path, Of([Show("Severance", "start-next")], minutes: 90));

        var cut = Open();

        Assert.Equal(["1 h 30 min on your list"], Tiles(cut));
    }

    [Theory]
    [InlineData(1, "1 week")]
    [InlineData(8, "8 weeks")]
    [InlineData(9, "2 months")]
    [InlineData(52, "12 months")]
    [InlineData(103, "24 months")]
    [InlineData(104, "2 years")]
    [InlineData(260, "5 years")]
    public void The_time_to_clear_is_in_weeks_then_months_then_years(int weeks, string said)
    {
        Service.Get(Path, Of([Show("Severance", "start-next")], perWeek: 300, weeks: weeks));

        var cut = Open();

        Assert.Equal($"{said} to clear at your 5 h a week", Tiles(cut)[1]);
    }

    [Fact]
    public void Dropped_shows_are_listed_while_their_flag_is_on_the_likeliest_to_reward_going_back_first()
    {
        FlagsOn.Add(FeatureFlags.WorthGoingBack);
        var better = Dropped("The Leftovers", "better", new ComebackFrom(2, false, 8.9));
        Service.Get(Path, Of([], [Dropped("Under the Dome", "worse"), Dropped("Dark", "unknown"), better, Dropped("Suits", "same"), Dropped("Parks and Recreation", "gets-good")]));

        var cut = Open();

        var group = cut.WaitForElement(".backlog-group");
        Assert.Equal("Dropped: worth going back? 5", Text(group.QuerySelector("h2")!));
        Assert.Equal(["Parks and Recreation", "The Leftovers", "Suits", "Dark", "Under the Dome"], group.QuerySelectorAll("a.strong").Select(a => a.TextContent));
        Assert.Equal(["It gets good soon", "It gets better from season 2", "More of the same", "Hard to say", "It doesn't recover"],
            group.QuerySelectorAll(".comeback-headline").Select(h => h.TextContent));
        var row = group.QuerySelectorAll(".backlog-list > li")[1];
        Assert.Equal("Stopped at S02E03, 12 days ago · 5 h left", Text(row.QuerySelector(".backlog-body > .muted")!));
        Assert.All(row.QuerySelectorAll("a"), a => Assert.Equal($"shows/{better.ShowId}", a.GetAttribute("href")));
    }

    [Fact]
    public void Dropped_shows_are_left_out_while_their_flag_is_off()
    {
        Service.Get(Path, Of([Show("Severance", "start-next")], [Dropped("Suits", "same")]));

        var cut = Open();

        Assert.Equal(["Start next 1"], cut.FindAll(".backlog-group h2").Select(Text));
        Assert.DoesNotContain("Suits", cut.Markup);
    }

    [Fact]
    public void A_member_with_nothing_waiting_and_nothing_dropped_is_told_so_and_shown_no_totals()
    {
        Service.Get(Path, Of([], minutes: 0));

        var cut = Open();

        Assert.Contains("Nothing waiting.", cut.Find(".notice").TextContent);
        Assert.Empty(cut.FindAll(".backlog-totals"));
    }

    [Fact]
    public void A_backlog_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".backlog-group"));

        Service.Get(Path, Of([Show("Severance", "start-next")]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".backlog-group");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact]
    public void A_backlog_the_service_has_no_answer_for_says_so_and_stops_waiting()
    {
        // Nothing answers: the client reads the 404 as no backlog at all.
        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("Your backlog isn't available right now.", cut.Find("[role=alert]").TextContent));
        Assert.DoesNotContain("Sorting your list…", cut.Markup);
    }

    [Fact]
    public void Only_dropped_shows_and_no_section_for_them_is_nothing_waiting()
    {
        Service.Get(Path, Of([], [Dropped("Lost", "better")]));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("Nothing waiting.", cut.Markup));
        Assert.Empty(cut.FindAll(".backlog-totals"));
    }
}
