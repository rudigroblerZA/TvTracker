using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// While you wait: for each show a member is caught up on and that is coming back, finished shows they can watch
/// from start to end before it does, at the pace they have been watching.
/// </summary>
public class WhileYouWaitPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/while-you-wait";

    private static WaitPick Pick(string title, int episodes = 10, int minutes = 600, double value = 8.2, double alike = 0.6, int spare = 10,
        params string[] reasons) => new(Guid.NewGuid(), title, null, episodes, minutes, value, null, alike, new DateOnly(2027, 2, 14), spare, reasons);

    private static Wait For(string title, string kind = "season", int? season = 3, int days = 90, int budget = 3600, params WaitPick[] picks) =>
        new(Guid.NewGuid(), title, null, kind, new DateOnly(2027, 3, 7), season, days, budget, picks);

    private static WhileYouWait Of(params Wait[] waits) => new(420, false, null, waits);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<WhileYouWaitPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page, opened by a member once the waits are in or have failed.
    /// </summary>
    private IRenderedComponent<WhileYouWaitPage> Open()
    {
        SignIn();
        var cut = Render<WhileYouWaitPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Working out what fits…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_waits()
    {
        Service.Get(Path, Of(For("Severance", picks: Pick("Devs"))));

        var cut = Render<WhileYouWaitPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to find something to watch while your shows are away.", cut.Markup));
        Assert.DoesNotContain("Severance", cut.Markup);
    }

    [Fact]
    public void With_nothing_coming_back_in_time_it_says_so_and_points_to_the_waiting_room()
    {
        Service.Get(Path, Of());

        var cut = Open();

        Assert.Contains("Nothing to fill: none of the shows you're caught up on has a return between a week and six months away. The waiting room has the rest.",
            Texts(cut, "p.muted"));
        Assert.Equal("waiting", cut.FindAll("a").Single(a => a.TextContent == "waiting room").GetAttribute("href"));
        Assert.Empty(cut.FindAll("section"));
        Assert.DoesNotContain("a week over the last 8 weeks", cut.Markup);
    }

    [Theory]
    [InlineData(null, 420, "At your pace of 7 h a week over the last 8 weeks.")]
    [InlineData(null, 90, "At your pace of 1 h 30 min a week over the last 8 weeks.")]
    [InlineData("no-runtimes", 300, "The episodes you've watched lately have no running times, so this assumes 5 h a week.")]
    [InlineData("nothing-watched", 300, "You haven't watched anything in the last 8 weeks, so this assumes 5 h a week.")]
    public void The_pace_is_the_members_own_or_one_assumed_with_why(string? because, int perWeek, string said)
    {
        Service.Get(Path, new WhileYouWait(perWeek, because is not null, because, [For("Severance")]));

        var cut = Open();

        Assert.Contains(said, Texts(cut, "p.muted.small"));
    }

    [Fact]
    public void A_wait_says_what_is_coming_when_how_far_off_and_how_much_there_is_room_for()
    {
        var severance = For("Severance", "season", 3, days: 90, budget: 3600);
        Service.Get(Path, Of(severance, For("The Bear", "episode", null, days: 12, budget: 480), For("Andor", "forecast", 2, days: 150, budget: 6000)));

        var cut = Open();

        Assert.Equal(["Severance", "The Bear", "Andor"], Texts(cut, "section h2"));
        Assert.Equal($"shows/{severance.ShowId}", cut.Find("section h2 a").GetAttribute("href"));
        Assert.Equal(
        [
            "Season 3 premieres on 7 March 2027, in 90 days · room for 60 h at your pace",
            "Next episode on 7 March 2027, in 12 days · room for 8 h at your pace",
            "Season 2 likely around March 2027, about 150 days away (a forecast) · room for 100 h at your pace"
        ], Texts(cut, "section > p.muted").Where(t => t.Contains("room for", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_wait_nothing_fits_in_says_so_and_lists_nothing()
    {
        Service.Get(Path, Of(For("Severance", days: 8, budget: 60)));

        var cut = Open();

        Assert.Equal("Nothing finished that you haven't started fits in that time.", Texts(cut, "section > p.muted")[1]);
        Assert.Empty(cut.FindAll(".backlog-list"));
    }

    [Fact]
    public void A_pick_says_how_long_it_is_when_it_would_be_done_why_its_here_and_what_its_worth_and_links_to_itself()
    {
        var devs = Pick("Devs", episodes: 8, minutes: 400, value: 8.06, spare: 10, reasons: ["Like Severance: workplace, mystery", "Sticks the landing"]);
        Service.Get(Path, Of(For("Severance", picks: [devs, Pick("Threads", episodes: 1, minutes: 112)])));

        var cut = Open();

        Assert.Equal(["8 episodes · 7 h · done around 14 February, 10 days to spare", "1 episode · 1 h 52 min · done around 14 February, 10 days to spare"],
            Texts(cut, ".backlog-body > .muted"));
        var row = cut.Find(".backlog-list > li");
        Assert.Equal(["Like Severance: workplace, mystery", "Sticks the landing"], row.QuerySelectorAll(".backlog-reasons li").Select(l => l.TextContent));
        Assert.Equal("8.1", row.QuerySelector(".rating-pill")!.TextContent);
        Assert.All(row.QuerySelectorAll("a"), a => Assert.Equal($"shows/{devs.ShowId}", a.GetAttribute("href")));
    }

    [Theory]
    [InlineData(-2, "just in time")]
    [InlineData(0, "just in time")]
    [InlineData(1, "a day to spare")]
    [InlineData(2, "2 days to spare")]
    [InlineData(13, "13 days to spare")]
    [InlineData(14, "2 weeks to spare")]
    [InlineData(27, "3 weeks to spare")]
    [InlineData(28, "4 weeks to spare")]
    public void The_time_to_spare_is_in_days_then_whole_weeks(int days, string said)
    {
        Service.Get(Path, Of(For("Severance", picks: Pick("Devs", spare: days))));

        var cut = Open();

        Assert.EndsWith($"done around 14 February, {said}", Text(cut.Find(".backlog-body > .muted")), StringComparison.Ordinal);
    }

    [Fact(Skip = "BUG: the time zone is read before the session is loaded, so the waits are asked for with no tz")]
    public void The_waits_are_asked_for_in_the_members_time_zone()
    {
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "Africa/Johannesburg", "ZA", "en"));
        Service.Get(Path, Of(For("Severance")));

        Open();

        Assert.Equal(["tz=Africa%2FJohannesburg"], Service.Queries(Path));
    }

    [Fact]
    public void Waits_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section"));

        Service.Get(Path, Of(For("Severance", picks: Pick("Devs"))));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".backlog-list");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Working out what fits…\" for good and says nothing")]
    public void Waits_the_service_has_no_answer_for_say_so_and_stop_the_working_out()
    {
        // Nothing answers: the client reads the 404 as no answer at all.
        SignIn();
        var cut = Render<WhileYouWaitPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Working out what fits…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
