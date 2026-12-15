using Catalog.SyncWorker;

namespace Catalog.UnitTests;

public class StuckShowsTests
{
    private readonly StuckShows<string> stuck = new();

    private void EndsRounds(string show, int rounds)
    {
        for (var i = 0; i < rounds; i++)
        {
            Assert.False(stuck.IsTheShows(show, answered: 0));
        }
    }

    [Fact]
    public void A_show_is_asked_about_in_its_turn_until_rounds_have_ended_at_it_three_times()
    {
        EndsRounds("a", 2);
        Assert.Equal(["a", "b", "c"], stuck.InOrder(["a", "b", "c"], s => s));

        EndsRounds("a", 1);

        Assert.Equal(["b", "c", "a"], stuck.InOrder(["a", "b", "c"], s => s));
    }

    [Fact]
    public void A_show_set_aside_that_fails_after_another_answered_is_the_trouble_itself()
    {
        EndsRounds("a", StuckShows<string>.Rounds);

        Assert.True(stuck.IsTheShows("a", answered: 1));

        // Put off by the caller, and back in its turn when it is due again.
        Assert.Equal(["a", "b"], stuck.InOrder(["a", "b"], s => s));
    }

    [Fact]
    public void While_nothing_answers_nothing_is_the_shows_however_long_it_lasts()
    {
        EndsRounds("a", StuckShows<string>.Rounds);
        EndsRounds("b", StuckShows<string>.Rounds);

        // Both set aside, in the order given; neither is put off while the service answers for nothing.
        Assert.Equal(["c", "a", "b"], stuck.InOrder(["a", "b", "c"], s => s));
        EndsRounds("c", 5);
        EndsRounds("a", 5);
    }

    [Fact]
    public void A_failure_after_another_answered_is_not_the_shows_the_first_time()
    {
        Assert.False(stuck.IsTheShows("b", answered: 4));
    }

    [Fact]
    public void A_show_that_answers_starts_from_nothing()
    {
        EndsRounds("a", StuckShows<string>.Rounds);

        stuck.Answered("a");

        Assert.Equal(["a", "b"], stuck.InOrder(["a", "b"], s => s));
        Assert.False(stuck.IsTheShows("a", answered: 1));
    }
}
