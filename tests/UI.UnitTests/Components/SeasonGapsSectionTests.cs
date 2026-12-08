using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The waits between a show's seasons on its page: what is usual, the longest, each as a bar, and for a running
/// show how long it has been since its last episode. It is an extra: nothing shows when there is no wait worth
/// saying, or when it can't be read.
/// </summary>
public class SeasonGapsSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid();

    private static readonly string Path = $"catalog/api/v1/shows/{Show}/season-gaps";

    private static readonly DateOnly Since = new(2026, 4, 5), Back = new(2027, 1, 14);

    private static SeasonGap Gap(int to, int days, bool scheduled = false) => new(to - 1, to, new DateOnly(2020, 1, 1), new DateOnly(2021, 1, 1), days, scheduled);

    private static SeasonGaps Gaps(IReadOnlyList<SeasonGap> gaps, int? typical = null, WaitingNow? now = null) =>
        new(Show, gaps, typical, gaps.Count == 0 ? null : gaps.MaxBy(g => g.Days), now);

    private IRenderedComponent<SeasonGapsSection> Open()
    {
        var cut = Render<SeasonGapsSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private IRenderedComponent<SeasonGapsSection> Open(SeasonGaps gaps)
    {
        Service.Get(Path, gaps);
        var cut = Open();
        cut.WaitForElement("h2");
        return cut;
    }

    [Fact]
    public void A_show_with_no_waits_known_has_no_section()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Waits_that_cant_be_read_leave_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void One_season_and_a_short_wait_since_its_last_episode_is_nothing_to_say()
    {
        Service.Get(Path, Gaps([], now: new WaitingNow(Since, 30, Back)));

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void It_says_how_far_apart_seasons_usually_came_and_which_wait_was_the_longest()
    {
        var cut = Open(Gaps([Gap(2, 335), Gap(3, 350), Gap(4, 1000)], 340));

        Assert.Equal("Between seasons", cut.Find("h2").TextContent);
        Assert.Equal(["Seasons usually came 11 months apart; the longest wait was before season 4: 2 years 9 months."], Texts(cut, "section > p"));
    }

    [Fact]
    public void Without_a_usual_wait_it_names_only_the_longest()
    {
        var cut = Open(Gaps([Gap(2, 335), Gap(3, 548)]));

        Assert.Equal(["The longest wait was before season 3: 1 year 6 months."], Texts(cut, "section > p"));
    }

    [Fact]
    public void A_single_wait_is_said_as_the_time_between_its_two_seasons()
    {
        var cut = Open(Gaps([Gap(2, 335)]));

        Assert.Equal(["11 months between season 1 and season 2."], Texts(cut, "section > p"));
    }

    [Fact]
    public void Each_wait_is_a_bar_against_the_longest_and_one_still_to_come_says_it_is_scheduled()
    {
        var cut = Open(Gaps([Gap(2, 500), Gap(3, 10), Gap(4, 1000, scheduled: true)]));

        Assert.Equal(["S1 → S2 1 year 4 months", "S2 → S3 10 days", "S3 → S4 2 years 9 months (scheduled)"], cut.FindAll(".gap-bars li").Select(Words));
        // The shortest still shows as a sliver.
        Assert.Equal(["width: 50%", "width: 2%", "width: 100%"], cut.FindAll(".gap-fill").Select(f => f.GetAttribute("style")));
        Assert.Equal([false, false, true], cut.FindAll(".gap-fill").Select(f => f.ClassList.Contains("scheduled")));
    }

    [Fact]
    public void A_running_show_long_without_an_episode_and_with_no_date_says_how_long_it_has_been()
    {
        var cut = Open(Gaps([], now: new WaitingNow(Since, 243, null)));

        Assert.Equal([$"No new episode for 8 months (since {Since:d MMM yyyy}), and no return date yet."], Texts(cut, "section > p"));
        Assert.Empty(cut.FindAll(".gap-bars"));
    }

    [Fact]
    public void A_show_with_a_date_to_return_says_when_its_last_episode_was_and_when_it_is_back()
    {
        var cut = Open(Gaps([Gap(2, 335)], now: new WaitingNow(Since, 21, Back)));

        Assert.Equal([$"Last episode {Since:d MMM yyyy}, 3 weeks ago; back on {Back:d MMM yyyy}.", "11 months between season 1 and season 2."], Texts(cut, "section > p"));
    }

    [Fact]
    public void A_short_wait_since_the_last_episode_with_no_date_goes_unsaid()
    {
        var cut = Open(Gaps([Gap(2, 335)], now: new WaitingNow(Since, 21, null)));

        Assert.Equal(["11 months between season 1 and season 2."], Texts(cut, "section > p"));
    }
}
