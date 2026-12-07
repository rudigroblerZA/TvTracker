namespace Analytics.UnitTests;

/// <summary>
/// "It's complicated": the status each show gets from the viewer's follows, watches and ratings, and the viewer's own.
/// </summary>
public class RelationshipsTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);

    private static ShowHistory Show(int aired, int watched, IEnumerable<int> daysAgo, bool ended = false, int? stars = null, int? followedDaysAgo = null,
        bool bulk = false, string title = "Test show")
    {
        var marks = daysAgo.OrderByDescending(d => d).Select(d => Now.AddDays(-d)).ToList();
        return new ShowHistory(Guid.NewGuid(), title, null, ended, aired, watched, followedDaysAgo is { } f ? Now.AddDays(-f) : null, stars, marks,
            bulk ? [] : marks);
    }

    private static string? Status(ShowHistory show) => Relationships.Classify(show, Now)?.Key;

    [Fact]
    public void A_followed_show_with_nothing_watched_is_a_soft_launch_and_one_neither_followed_nor_started_has_no_status()
    {
        var followed = Relationships.Classify(Show(10, 0, [], followedDaysAgo: 45), Now);

        Assert.Equal(("soft-launch", "Followed 6 weeks ago. Not one episode watched."), followed);
        Assert.Null(Status(Show(10, 0, [])));
    }

    [Fact]
    public void Everything_watched_is_committed_while_the_show_runs_and_an_ex_once_it_has_ended()
    {
        Assert.Equal("committed", Status(Show(4, 4, [40, 33, 26, 5])));
        Assert.Equal("ex", Status(Show(4, 4, [40, 33, 26, 20], ended: true)));
        Assert.Equal("got-away", Status(Show(4, 4, [40, 33, 26, 20], ended: true, stars: 5)));
    }

    [Fact]
    public void Many_episodes_in_the_first_days_and_then_silence_is_love_bombing()
    {
        // Seven in two days, a hundred days ago.
        var show = Show(20, 7, [100, 100, 100, 99, 99, 99, 99]);

        Assert.Equal(("love-bombed", "7 episodes in 1 day, then nothing for 3 months."), Relationships.Classify(show, Now));
    }

    [Fact]
    public void Marking_old_episodes_in_bulk_today_does_not_make_an_abandoned_show_recent()
    {
        // Three episodes watched a year ago, then twenty ticked off at once today.
        var timed = new List<DateTime> { Now.AddDays(-372), Now.AddDays(-371), Now.AddDays(-370) };
        var show = new ShowHistory(Guid.NewGuid(), "Test show", null, false, 40, 23, null, null,
            [.. timed, .. Enumerable.Repeat(Now, 20)], timed);

        var status = Relationships.Classify(show, Now);

        Assert.Equal("ghosted", status?.Key);
        Assert.StartsWith("Nothing for 12 months.", status?.Line, StringComparison.Ordinal);
    }

    [Fact]
    public void Going_steady_counts_the_episodes_watched_lately_not_the_ones_marked_in_bulk()
    {
        var timed = new List<DateTime> { Now.AddDays(-20), Now.AddDays(-10), Now.AddDays(-3) };
        var show = new ShowHistory(Guid.NewGuid(), "Test show", null, false, 40, 13, null, null,
            [.. timed, .. Enumerable.Repeat(Now, 10)], timed);

        Assert.Equal(("steady", "3 episodes in the last four weeks, 27 to go."), Relationships.Classify(show, Now));
    }

    [Fact]
    public void A_back_catalogue_marked_in_bulk_is_not_love_bombing()
    {
        Assert.Equal("ghosted", Status(Show(20, 8, Enumerable.Repeat(100, 8), bulk: true)));
    }

    [Fact]
    public void Episodes_left_and_nothing_for_two_months_is_ghosted()
    {
        var show = Show(10, 4, [90, 83, 76, 69]);

        Assert.Equal(("ghosted", "Nothing for 2 months. 6 episodes left on read."), Relationships.Classify(show, Now));
    }

    [Fact]
    public void Coming_back_again_and_again_over_months_without_finishing_is_a_situationship()
    {
        var show = Show(20, 4, [150, 100, 60, 20]);

        Assert.Equal(("situationship", "On and off for 4 months: back 3 times, 4 of 20 episodes, never finished."), Relationships.Classify(show, Now));
    }

    [Fact]
    public void A_few_recent_episodes_is_the_talking_stage_regular_watching_is_going_steady_and_a_quiet_month_is_a_break()
    {
        Assert.Equal("talking", Status(Show(10, 2, [3, 2])));
        Assert.Equal(("steady", "5 episodes in the last four weeks, 5 to go."), Relationships.Classify(Show(10, 5, [20, 15, 10, 5, 1]), Now));
        Assert.Equal("break", Status(Show(10, 5, [50, 48, 46, 44, 40])));
    }

    [Fact]
    public void A_show_rated_low_and_watched_anyway_is_toxic_even_when_finished()
    {
        var show = Show(10, 10, Enumerable.Range(1, 10), ended: true, stars: 2);

        Assert.Equal(("toxic", "You gave it 2 stars. You've watched 10 episodes."), Relationships.Classify(show, Now));
        // A couple of episodes of something disliked is just a show that was dropped.
        Assert.Equal("talking", Status(Show(10, 2, [3, 2], stars: 1)));
    }

    [Fact]
    public void More_messy_shows_than_ones_going_well_makes_it_complicated()
    {
        var all = Relationships.Of(
        [
            Show(10, 5, [20, 15, 10, 5, 1], title: "Steady"),
            Show(10, 4, [90, 83, 76, 69], title: "Ghost one"),
            Show(10, 4, [95, 83, 76, 70], title: "Ghost two"),
            Show(20, 4, [150, 100, 60, 20], title: "On and off"),
            Show(10, 0, [], followedDaysAgo: 10, title: "Not started")
        ], Now);

        Assert.True(all.Enough);
        Assert.Equal(new RelationshipStatusDto("complicated", "It's complicated", "1 situationship, 2 ghosted, against 1 going well."), all.Status);
        Assert.Equal(["steady", "situationship", "soft-launch", "ghosted"], all.Groups.Select(g => g.Key));
        // Two of the four started.
        Assert.Null(all.GhostRate);
        Assert.Equal(("On and off", 130), (all.Longest!.Title, all.Longest.Days));
        // The most recently heard of first.
        Assert.Equal(["Ghost one", "Ghost two"], all.Groups[3].Shows.Select(s => s.Title));
    }

    [Fact]
    public void One_show_going_well_is_a_relationship_several_an_open_one_and_too_few_shows_say_nothing()
    {
        var one = Relationships.Of([Show(4, 4, [40, 5], title: "Harbour"), Show(5, 5, [300], ended: true), Show(9, 0, [], followedDaysAgo: 3)], Now);
        var two = Relationships.Of([Show(4, 4, [40, 5]), Show(10, 5, [20, 15, 10, 5, 1]), Show(5, 5, [300], ended: true)], Now);
        var few = Relationships.Of([Show(4, 4, [40, 5]), Show(10, 5, [20, 15, 10, 5, 1])], Now);

        Assert.Equal(("taken", "It's Harbour. The rest is history."), (one.Status!.Key, one.Status.Line));
        Assert.Equal("open", two.Status!.Key);
        Assert.Equal((false, 2), (few.Enough, few.Shows));
        Assert.Null(few.Status);
        Assert.Equal(2, few.Groups.Count);
    }

    [Fact]
    public void The_ghosting_rate_is_of_the_shows_started_once_there_are_five()
    {
        var all = Relationships.Of(
        [
            Show(10, 4, [90, 83, 76, 69]), Show(20, 7, [100, 100, 100, 99, 99, 99, 99]), Show(4, 4, [40, 5]), Show(5, 5, [300], ended: true),
            Show(10, 5, [20, 15, 10, 5, 1]), Show(10, 0, [], followedDaysAgo: 10)
        ], Now);

        Assert.Equal(0.4, all.GhostRate);
    }

    [Theory]
    [InlineData(1, "1 day")]
    [InlineData(13, "13 days")]
    [InlineData(14, "2 weeks")]
    [InlineData(59, "8 weeks")]
    [InlineData(60, "2 months")]
    [InlineData(729, "24 months")]
    [InlineData(730, "2 years")]
    public void A_length_of_time_reads_in_its_largest_natural_unit(int days, string expected)
    {
        Assert.Equal(expected, Relationships.Span(days));
    }
}
