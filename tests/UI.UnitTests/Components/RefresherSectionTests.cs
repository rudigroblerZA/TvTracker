using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// "Previously on…" on a show's page: after a long break, where the member left off, why now, and a short rewatch
/// of episodes they have seen that fits the time they choose. It is an extra: nothing shows when no refresher is
/// due or it can't be read.
/// </summary>
public class RefresherSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Finale = Guid.NewGuid(), Opener = Guid.NewGuid();

    private static readonly string Path = $"analytics/api/v1/shows/{Show}/refresher";

    private static readonly RefresherEpisode LeftOff = new(Finale, 1, 9, "The We We Are", 45, 9.6, 5, "left-off");

    private static Refresher Due(int days = 210, RefresherAhead? ahead = null, RefresherReturn? returns = null, IReadOnlyList<RefresherEpisode>? plan = null,
        bool due = true, int budget = 120)
    {
        plan ??= [LeftOff];
        return new(Show, "Severance", null, due, DateTime.UtcNow.AddDays(-days), days, LeftOff, ahead ?? new RefresherAhead(4, 180, null, 2, 1), returns,
            budget, plan.Sum(e => e.Minutes), plan);
    }

    private IRenderedComponent<RefresherSection> Open()
    {
        var cut = Render<RefresherSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private static string[] Pressed(IRenderedComponent<RefresherSection> cut) =>
        [.. cut.FindAll(".chip").Where(c => c.GetAttribute("aria-pressed") == "true").Select(c => c.TextContent)];

    [Fact]
    public void With_no_refresher_for_the_show_the_section_is_left_out()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
        Assert.Equal(["minutes=120"], Service.Queries(Path));
    }

    [Fact]
    public void A_break_too_short_to_need_one_leaves_the_section_out()
    {
        Service.Get(Path, Due(due: false));

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void A_refresher_that_cant_be_read_leaves_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Theory]
    [InlineData(130, "4 months ago")]
    [InlineData(210, "7 months ago")]
    [InlineData(364, "12 months ago")]
    [InlineData(400, "a year ago")]
    [InlineData(800, "2 years ago")]
    public void It_names_the_show_and_says_where_the_member_left_off_and_how_long_ago(int days, string ago)
    {
        Service.Get(Path, Due(days));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("Previously on Severance", cut.Find("h2").TextContent));
        Assert.Equal($"You last watched S01E09 · The We We Are, {ago}.", Text(cut.Find("h2 + p")));
        Assert.Equal($"episodes/{Finale}", cut.Find("h2 + p a").GetAttribute("href"));
    }

    [Fact]
    public void A_new_season_on_its_way_is_the_reason_with_what_is_still_to_watch()
    {
        Service.Get(Path, Due(returns: new RefresherReturn(2, DateTimeOffset.UtcNow.AddDays(20).AddHours(2), true)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("Season 2 starts in 20 days, and you have 4 episodes (3 h) still to watch.", Text(cut.Find(".refresher-why"))));
    }

    [Fact]
    public void A_member_who_has_seen_it_all_is_told_only_when_the_next_episode_airs()
    {
        Service.Get(Path, Due(ahead: new RefresherAhead(0, 0, null, null, null), returns: new RefresherReturn(1, DateTimeOffset.UtcNow.AddDays(5).AddHours(2), false)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("The next new episode airs in 5 days. A quick rewatch first:", Text(cut.Find(".refresher-why"))));
    }

    [Fact]
    public void With_nothing_coming_the_reason_is_what_is_left_and_one_episode_is_said_as_one()
    {
        Service.Get(Path, Due(ahead: new RefresherAhead(1, 45, null, 2, 1)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("You have 1 episode (45 min) still to watch. A quick rewatch before you carry on:", Text(cut.Find(".refresher-why"))));
    }

    [Fact]
    public void Each_episode_to_rewatch_says_why_and_how_long_with_the_members_stars_or_else_the_rating()
    {
        Service.Get(Path, Due(plan:
        [
            new RefresherEpisode(Opener, 1, 1, "Good News About Hell", 57, 8.4, null, "season-premiere"),
            new RefresherEpisode(Guid.NewGuid(), 1, 7, "Defiant Jazz", 50, null, null, "season-best"),
            LeftOff
        ]));

        var cut = Open();

        cut.WaitForElement(".refresher-plan");
        Assert.Equal(
        [
            "S01E01 Good News About Hell Season premiere · 57 min8.4",
            "S01E07 Defiant Jazz Season highlight · 50 min",
            "S01E09 The We We Are Where you left off · 45 min★ 5"
        ], Texts(cut, ".refresher-plan > li"));
        Assert.Equal($"episodes/{Opener}", cut.Find(".refresher-plan a").GetAttribute("href"));
        Assert.Equal("3 episodes · 2 h 32 min · only episodes you've already seen", Text(cut.Find(".refresher-plan + p")));
    }

    [Theory]
    [InlineData("before-you-stopped", "Just before you stopped")]
    [InlineData("last-season-finale", "Last season's finale")]
    [InlineData("last-season-best", "Last season's highlight")]
    [InlineData("two-parter", "Other half of a two-parter")]
    public void Every_reason_for_an_episode_is_put_in_words(string why, string words)
    {
        Service.Get(Path, Due(plan: [LeftOff with { Why = why }]));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains($"{words} · 45 min", Text(cut.Find(".refresher-plan > li"))));
        Assert.Equal("1 episode · 45 min · only episodes you've already seen", Text(cut.Find(".refresher-plan + p")));
    }

    [Fact]
    public void Two_hours_is_the_time_to_start_with_and_choosing_another_asks_for_a_plan_that_fits_it()
    {
        Service.Get(Path, Due());
        Service.Get($"{Path}?minutes=240", Due(budget: 240, plan: [LeftOff, LeftOff with { EpisodeId = Opener, EpisodeNumber = 1, Title = "Good News About Hell" }]));
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["1 h", "2 h", "4 h"], Texts(cut, ".chip")));
        Assert.Equal(["2 h"], Pressed(cut));

        cut.FindAll(".chip")[2].Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".refresher-plan > li").Count));
        Assert.Equal(["minutes=120", "minutes=240"], Service.Queries(Path));
        Assert.Equal(["4 h"], Pressed(cut));
    }

    [Fact]
    public void A_time_whose_plan_cant_be_read_leaves_the_plan_and_the_time_it_was_made_for()
    {
        Service.Get(Path, Due());
        var cut = Open();
        cut.WaitForElement(".chip");
        Service.Fails(HttpMethod.Get, $"{Path}?minutes=60");

        cut.FindAll(".chip")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["minutes=120", "minutes=60"], Service.Queries(Path)));
        Assert.Single(cut.FindAll(".refresher-plan > li"));
        // The plan still shown is the two-hour one.
        Assert.Equal(["2 h"], Pressed(cut));
    }

    [Fact]
    public void Arriving_from_up_next_puts_the_reader_at_the_refresher_once_it_is_there()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"shows/{Show}#previously-on");
        Service.Get(Path, Due());

        var cut = Open();

        cut.WaitForElement("#previously-on-title");
        cut.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
    }
}
