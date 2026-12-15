using Catalog.SyncWorker;

namespace Catalog.UnitTests;

public class StuckShowsTests
{
    private readonly StuckShows<string> stuck = new();

    private void EndsRounds(string show, int rounds)
    {
        for (var i = 0; i < rounds; i++)
        {
            Assert.False(stuck.Failed(show));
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

        Assert.Equal(["b", "a"], stuck.InOrder(["a", "b"], s => s));
        stuck.Answered("b");
        Assert.True(stuck.Failed("a"));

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
        stuck.InOrder(["a", "b"], s => s);
        stuck.Answered("a");

        Assert.False(stuck.Failed("b"));
    }

    [Fact]
    public void A_show_that_answers_starts_from_nothing()
    {
        EndsRounds("a", StuckShows<string>.Rounds);

        stuck.Answered("a");

        Assert.Equal(["a", "b"], stuck.InOrder(["a", "b"], s => s));
    }

    [Fact]
    public void An_answer_in_an_earlier_round_says_nothing_about_this_one()
    {
        EndsRounds("a", StuckShows<string>.Rounds);
        stuck.Answered("b");

        // A new round, in which nothing has answered yet.
        stuck.InOrder(["a", "b"], s => s);

        Assert.False(stuck.Failed("a"));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 8)]
    [InlineData(7, 60)]
    [InlineData(500, 60)]
    public void The_wait_after_a_round_doubles_with_each_failed_round_in_a_row_up_to_an_hour(int failedRounds, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), PutOff.WaitAfter(TimeSpan.FromMinutes(1), failedRounds));
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.BadRequest, true)]
    [InlineData(System.Net.HttpStatusCode.UnprocessableEntity, true)]
    [InlineData(System.Net.HttpStatusCode.RequestTimeout, false)]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests, false)]
    [InlineData(System.Net.HttpStatusCode.InternalServerError, false)]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable, false)]
    public void Only_a_request_turned_down_is_about_the_show_at_once(System.Net.HttpStatusCode status, bool theShows)
    {
        Assert.Equal(theShows, PutOff.IsTheShows(new HttpRequestException("", null, status)));
        Assert.False(PutOff.IsTheShows(new System.Text.Json.JsonException()));
        Assert.False(PutOff.IsTheShows(new HttpRequestException("No route to host.")));
    }
}
