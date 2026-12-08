using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The catch-up planner on a show's page: what there is to watch before the new season, how that sits with the
/// member's own pace, the weeks it is spread over, and the essential cut as the other path. It is an extra: nothing
/// shows when there is no plan or it can't be read.
/// </summary>
public class CatchUpSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid();

    private static readonly string Path = $"analytics/api/v1/shows/{Show}/catch-up";

    private static readonly DateTimeOffset Premiere = DateTimeOffset.UtcNow.AddDays(20).AddHours(2);

    private static CatchUpPath Every(string? verdict = "doable", DateOnly? startBy = null) => new(12, 540, 4, 180, verdict, startBy);

    private static CatchUpEpisode Episode(int season, int number) => new(Guid.NewGuid(), season, number, $"Episode {number}", 45);

    private static CatchUpWeek Week(DateOnly starts, params CatchUpEpisode[] episodes) => new(starts, episodes.Sum(e => e.Minutes), episodes);

    private static CatchUpPlan Plan(CatchUpPath? full = null, CatchUpPath? cut = null, string path = "full", IReadOnlyList<CatchUpWeek>? weeks = null,
        int yours = 300, int daysLeft = 20) =>
        new(Show, "Severance", null, new CatchUpPremiere(3, Premiere), daysLeft, full ?? Every(), cut, yours, path,
            weeks ?? [Week(new DateOnly(2026, 3, 2), Episode(2, 1), Episode(2, 2))]);

    private IRenderedComponent<CatchUpSection> Open()
    {
        var cut = Render<CatchUpSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private static string Verdict(IRenderedComponent<CatchUpSection> cut) => Text(cut.Find(".catch-up-verdict"));

    [Fact]
    public void With_nothing_to_catch_up_on_the_section_is_left_out()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
        Assert.Equal(["cut=false"], Service.Queries(Path));
    }

    [Fact]
    public void A_plan_that_cant_be_read_leaves_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void It_says_which_season_is_coming_when_and_how_much_there_is_to_watch_first()
    {
        Service.Get(Path, Plan());

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("Catch up before season 3", cut.Find("h2").TextContent));
        Assert.Equal($"Season 3 starts {Premiere:d MMMM} (in 20 days). You have 12 episodes (9 h) to watch first.", Text(cut.Find("h2 + p")));
    }

    [Fact]
    public void One_episode_to_watch_is_said_as_one()
    {
        Service.Get(Path, Plan(new CatchUpPath(1, 45, 0.3, 15, "comfortable", null)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("You have 1 episode (45 min) to watch first.", Text(cut.Find("h2 + p"))));
        Assert.StartsWith("About 1 episode (15 min) a week.", Verdict(cut), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("comfortable", "good", "Comfortable: about half of what you usually watch (5 h a week).")]
    [InlineData("doable", "good", "Doable at your usual pace (5 h a week).")]
    [InlineData("tight", "warn", "Tight: more than your usual 5 h a week.")]
    [InlineData(null, "info", "Spread over the weeks until it starts.")]
    public void The_pace_it_takes_is_set_against_the_members_own(string? verdict, string tone, string advice)
    {
        Service.Get(Path, Plan(Every(verdict)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal($"About 4 episodes (3 h) a week. {advice}", Verdict(cut)));
        Assert.Contains($"tone-{tone}", cut.Find(".catch-up-verdict").ClassName);
    }

    [Theory]
    [InlineData(20, "about a week")]
    [InlineData(7, "about 2 weeks")]
    public void A_member_who_would_be_behind_is_told_how_long_after_it_starts_they_would_finish(int daysLeft, string late)
    {
        // 9 hours at 3 hours a week is 21 days.
        Service.Get(Path, Plan(Every("behind"), yours: 180, daysLeft: daysLeft));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal($"About 4 episodes (3 h) a week. At your usual 3 h a week, you'd finish {late} after it starts.", Verdict(cut)));
        Assert.Contains("tone-bad", cut.Find(".catch-up-verdict").ClassName);
    }

    [Fact]
    public void A_pace_with_room_says_the_day_to_start_by()
    {
        Service.Get(Path, Plan(Every("doable", new DateOnly(2026, 3, 9))));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.EndsWith($"Doable at your usual pace (5 h a week). Or start by {new DateOnly(2026, 3, 9):d MMM}.", Verdict(cut), StringComparison.Ordinal));
    }

    [Fact]
    public void A_tight_pace_doesnt_offer_a_day_to_start_by()
    {
        Service.Get(Path, Plan(Every("tight", new DateOnly(2026, 3, 9))));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.EndsWith("Tight: more than your usual 5 h a week.", Verdict(cut), StringComparison.Ordinal));
    }

    [Fact]
    public void Without_an_essential_cut_there_is_no_choice_of_path()
    {
        Service.Get(Path, Plan());

        var cut = Open();

        cut.WaitForElement(".catch-up");
        Assert.Empty(cut.FindAll(".chip"));
    }

    [Fact]
    public void With_an_essential_cut_both_paths_are_offered_and_the_cut_is_named_when_it_makes_the_pace_easier()
    {
        Service.Get(Path, Plan(Every("tight"), new CatchUpPath(6, 270, 2, 90, "doable", null)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Every episode · 9 h", "Essential cut · 4 h"], Texts(cut, ".chip")));
        Assert.Equal(["true", "false"], cut.FindAll(".chip").Select(c => c.GetAttribute("aria-pressed")));
        Assert.Equal("About 4 episodes (3 h) a week. Tight: more than your usual 5 h a week. The essential cut makes it doable.", Verdict(cut));
    }

    [Fact]
    public void Choosing_the_essential_cut_asks_for_it_and_shows_its_pace_and_weeks()
    {
        var short1 = new CatchUpPath(6, 270, 2, 90, "comfortable", null);
        Service.Get(Path, Plan(Every("tight"), short1));
        Service.Get($"{Path}?cut=true", Plan(Every("tight"), short1, "cut", [Week(new DateOnly(2026, 3, 2), Episode(2, 4))]));
        var cut = Open();
        cut.WaitForElement(".chip");

        cut.FindAll(".chip")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["false", "true"], cut.FindAll(".chip").Select(c => c.GetAttribute("aria-pressed"))));
        Assert.Equal(["cut=false", "cut=true"], Service.Queries(Path));
        Assert.Equal("About 2 episodes (1 h 30 min) a week. Comfortable: about half of what you usually watch (5 h a week).", Verdict(cut));
        Assert.Equal(["This week 1 episode · 45 min S02E04"], Texts(cut, ".catch-up-weeks > li"));
    }

    [Fact]
    public void A_path_that_cant_be_read_when_chosen_leaves_the_plan_as_it_was()
    {
        Service.Get(Path, Plan(Every("tight"), new CatchUpPath(6, 270, 2, 90, "doable", null)));
        var cut = Open();
        cut.WaitForElement(".chip");
        Service.Fails(HttpMethod.Get, $"{Path}?cut=true");

        cut.FindAll(".chip")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["cut=false", "cut=true"], Service.Queries(Path)));
        Assert.Equal(["true", "false"], cut.FindAll(".chip").Select(c => c.GetAttribute("aria-pressed")));
        Assert.StartsWith("About 4 episodes (3 h) a week.", Verdict(cut), StringComparison.Ordinal);
    }

    [Fact]
    public void The_first_two_weeks_are_shown_with_their_episodes_as_ranges_and_the_rest_wait_under_all_weeks()
    {
        var (first, second, third) = (new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 16));
        Service.Get(Path, Plan(weeks:
        [
            Week(first, Episode(2, 1), Episode(2, 2), Episode(2, 3), Episode(2, 5)),
            Week(second, Episode(2, 6), Episode(3, 1)),
            Week(third, Episode(3, 2))
        ]));

        var cut = Open();

        cut.WaitForElement(".catch-up-weeks");
        Assert.Equal(["This week 4 episodes · 3 h S02E01–E03, E05", $"Week of {second:d MMM} 2 episodes · 1 h 30 min S02E06 · S03E01"],
            Texts(cut, ".insight-card > .catch-up-weeks > li"));
        Assert.Equal("All 3 weeks", Text(cut.Find("details summary")));
        Assert.Equal([$"Week of {third:d MMM} 1 episode · 45 min S03E02"], Texts(cut, "details .catch-up-weeks > li"));
    }

    [Fact]
    public void Two_weeks_need_no_all_weeks()
    {
        Service.Get(Path, Plan(weeks: [Week(new DateOnly(2026, 3, 2), Episode(2, 1)), Week(new DateOnly(2026, 3, 9), Episode(2, 2))]));

        var cut = Open();

        cut.WaitForElement(".catch-up-weeks");
        Assert.Empty(cut.FindAll("details"));
    }

    [Fact]
    public void Arriving_from_up_next_puts_the_reader_at_the_plan_once_it_is_there()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"shows/{Show}#catch-up");
        Service.Get(Path, Plan());

        var cut = Open();

        cut.WaitForElement("#catch-up-title");
        cut.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
    }

    [Fact]
    public void Another_show_gets_its_own_plan()
    {
        var other = Guid.NewGuid();
        Service.Get(Path, Plan());
        var cut = Open();
        cut.WaitForElement(".catch-up");

        cut.Render(p => p.Add(s => s.ShowId, other));

        cut.WaitForAssertion(() => Assert.Contains($"GET analytics/api/v1/shows/{other}/catch-up", Service.Calls));
        cut.WaitForAssertion(() => Assert.Empty(cut.Markup.Trim()));
    }
}
