using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Tonight's plan as made: how long it is against the time asked for, each show's episodes in order, and what can
/// be done with it (start, swap a show out, undo the swaps, mark it all watched), alone or with someone.
/// <see cref="TonightTests"/> reads the page that makes the plan; this reads the plan it is handed.
/// </summary>
public class TonightPlanViewTests : PageTests
{
    private static readonly Guid Sitcom = Guid.NewGuid(), Drama = Guid.NewGuid(), First = Guid.NewGuid();

    private static readonly SocialPerson Bea = new("bea", "Bea", 0, 0, true, true, false);

    private static TonightBlock Block(Guid show, string title, string reason, params TonightEpisode[] episodes) =>
        new(new TonightShow(show, title, null, [], WatchStatus.Watching, null, 0, episodes), episodes, episodes.Sum(e => e.RuntimeMinutes), reason);

    private static TonightPlan Plan(string? mood = null, params TonightBlock[] blocks) => new(blocks, blocks.Sum(b => b.Minutes), 120, mood);

    private static readonly TonightPlan Evening = Plan(null,
        Block(Sitcom, "Sitcom", "Next up: S01E01", new TonightEpisode(First, 1, 1, "Pilot", 22, false), new TonightEpisode(Guid.NewGuid(), 1, 2, "", 24, true)),
        Block(Drama, "Drama", "Watched this week", new TonightEpisode(Guid.NewGuid(), 2, 5, "The Turn", 58, false)));

    private IRenderedComponent<TonightPlanView> Open(TonightPlan plan, Action<ComponentParameterCollectionBuilder<TonightPlanView>>? more = null) =>
        Render<TonightPlanView>(p =>
        {
            p.Add(v => v.Plan, plan);
            more?.Invoke(p);
        });

    private static IEnumerable<string> Buttons(IRenderedComponent<TonightPlanView> cut) => cut.FindAll("button").Select(b => b.TextContent);

    [Fact]
    public void It_says_how_long_the_plan_is_against_the_time_asked_for_and_how_many_episodes()
    {
        var cut = Open(Evening);

        Assert.Equal("1 h 44 min of 2 h · 3 episodes Start watching", Text(cut.Find(".tonight-summary")));
        Assert.Equal($"episodes/{First}", cut.Find(".tonight-actions a.btn").GetAttribute("href"));
    }

    [Fact]
    public void One_episode_is_said_as_one_and_a_mood_planned_for_is_quoted()
    {
        var cut = Open(Plan("Cosy", Block(Drama, "Drama", "Fits “Cosy”", new TonightEpisode(First, 2, 5, "The Turn", 58, false))));

        Assert.Equal("58 min of 2 h · 1 episode · “Cosy” Start watching", Text(cut.Find(".tonight-summary")));
    }

    [Fact]
    public void Each_show_has_its_time_why_it_is_there_and_its_episodes_in_order()
    {
        var cut = Open(Evening);

        Assert.Equal(["Sitcom 46 min", "Drama 58 min"], Texts(cut, ".tonight-block .section-head"));
        Assert.Equal(["Next up: S01E01", "Watched this week"], Texts(cut, ".tonight-block-body > .muted"));
        // An episode without a title goes by its number; a length that is a guess says so.
        Assert.Equal(["S01E01 · Pilot · 22 min", "S01E02 · about 24 min", "S02E05 · The Turn · 58 min"], Texts(cut, ".tonight-episodes li"));
        Assert.Equal([$"shows/{Sitcom}", $"shows/{Sitcom}", $"episodes/{First}"], cut.FindAll(".tonight-block a").Take(3).Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Swapping_a_show_out_tells_the_page_which()
    {
        var swapped = new List<Guid>();
        var cut = Open(Evening, p => p.Add(v => v.OnSwap, swapped.Add));

        cut.FindAll(".tonight-block button")[1].Click();

        Assert.Equal("Swap for something else", cut.FindAll(".tonight-block button")[1].TextContent);
        Assert.Equal([Drama], swapped);
    }

    [Fact]
    public void Swaps_can_be_undone_only_once_a_show_was_swapped_out()
    {
        var undone = 0;
        Assert.DoesNotContain("Undo swaps", Buttons(Open(Evening)));
        var cut = Open(Evening, p => p.Add(v => v.Swapped, true).Add(v => v.OnResetSwaps, () => undone++));

        cut.Find(".tonight-actions button").Click();

        Assert.Equal("Undo swaps", cut.Find(".tonight-actions button").TextContent);
        Assert.Equal(1, undone);
    }

    [Fact]
    public void A_plan_for_one_is_marked_watched_by_the_member_and_says_what_that_does()
    {
        var marked = 0;
        var cut = Open(Evening, p => p.Add(v => v.OnMarkWatched, () => marked++));

        Assert.Equal("I watched all of this Marks every episode in the plan watched, and plans again.", Text(cut.Find(".tonight-result > p")));
        cut.Find(".tonight-result > p button").Click();

        Assert.Equal(1, marked);
        Assert.False(cut.Find(".tonight-result > p button").HasAttribute("disabled"));
    }

    [Fact]
    public void While_the_plan_is_being_marked_it_cant_be_marked_again()
    {
        var cut = Open(Evening, p => p.Add(v => v.Marking, true));

        Assert.True(cut.Find(".tonight-result > p button").HasAttribute("disabled"));
    }

    [Fact]
    public void A_plan_for_two_is_marked_for_the_member_and_says_the_other_marks_their_own()
    {
        var cut = Open(Evening, p => p.Add(v => v.Partner, Bea));

        Assert.Equal("We watched all of this Marks the plan watched for you, and plans again; Bea marks their own.", Text(cut.Find(".tonight-result > p")));
    }

    [Fact]
    public void An_episode_one_of_the_two_has_seen_says_whose_rewatch_it_is()
    {
        var plan = Plan(null, Block(Drama, "Drama", "You're both here",
            new TonightEpisode(First, 2, 5, "The Turn", 58, false, "you"), new TonightEpisode(Guid.NewGuid(), 2, 6, "After", 58, false, "them"),
            new TonightEpisode(Guid.NewGuid(), 2, 7, "New to both", 58, false)));

        var cut = Open(plan, p => p.Add(v => v.Partner, Bea));

        Assert.Equal(["Rewatch for you", "Rewatch for Bea"], Texts(cut, ".tonight-episodes .tag"));
    }

    [Fact]
    public void Under_a_plan_for_two_the_shows_they_are_too_far_apart_in_are_listed()
    {
        ApartShow[] apart = [new(Guid.NewGuid(), "Lost", "you", 12), new(Guid.NewGuid(), "Fringe", "them", 3)];

        var cut = Open(Evening, p => p.Add(v => v.Partner, Bea).Add(v => v.Apart, apart));

        Assert.Equal("Too far apart tonight: Lost (you're 12 episodes ahead), Fringe (Bea is 3 episodes ahead).", Text(cut.Find(".tonight-result > p.muted")));
    }

    [Fact]
    public void A_plan_for_one_lists_no_shows_apart()
    {
        var cut = Open(Evening, p => p.Add(v => v.Apart, [new ApartShow(Guid.NewGuid(), "Lost", "you", 12)]));

        Assert.DoesNotContain("Too far apart", cut.Markup);
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public void While_a_new_plan_is_being_made_the_one_shown_is_marked_as_on_its_way_out(bool planning, string busy)
    {
        var cut = Open(Evening, p => p.Add(v => v.Planning, planning));

        Assert.Equal(busy, cut.Find(".tonight-result").GetAttribute("aria-busy"));
        Assert.Equal(planning, cut.Find(".tonight-result").ClassList.Contains("stale"));
    }
}
