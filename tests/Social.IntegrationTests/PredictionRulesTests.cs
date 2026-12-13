using Social.API.Predictions;
using Social.Data;

namespace Social.IntegrationTests;

/// <summary>
/// The rules of Plot twist by themselves: what a question may be and is worth, when a league locks, and scores.
/// </summary>
public sealed class PredictionRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void There_are_ten_templates_each_a_question_that_would_be_accepted()
    {
        Assert.Equal(10, PredictionRules.Templates.Count);
        Assert.Equal(10, PredictionRules.Templates.Select(t => t.Text).Distinct().Count());
        // A pick-one template has no options of its own: the group writes those.
        Assert.All(PredictionRules.Templates, t => Assert.Null(PredictionRules.Problem(t.Text, t.Kind, t.Kind == PredictionKind.PickOne ? ["A", "B"] : [])));
    }

    [Theory]
    [InlineData("yes-no", PredictionKind.YesNo, 10)]
    [InlineData(" Pick-One ", PredictionKind.PickOne, 15)]
    [InlineData("number", PredictionKind.Number, 15)]
    public void A_kind_has_a_name_and_its_points(string name, PredictionKind kind, int points)
    {
        Assert.Equal(kind, PredictionRules.Kind(name));
        Assert.Equal(name.Trim().ToLowerInvariant(), PredictionRules.Name(kind));
        Assert.Equal(points, PredictionRules.Points(kind));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pick-several")]
    public void Any_other_kind_is_unknown(string? name) => Assert.Null(PredictionRules.Kind(name));

    [Fact]
    public void Options_are_trimmed_without_blanks_or_repeats_and_only_for_pick_one()
    {
        Assert.Equal(["Ada", "Bob"], PredictionRules.Options(PredictionKind.PickOne, [" Ada ", "", null, "Bob", "ada"]));
        Assert.Empty(PredictionRules.Options(PredictionKind.YesNo, ["Ada", "Bob"]));
        Assert.Empty(PredictionRules.Options(PredictionKind.PickOne, null));
    }

    [Fact]
    public void A_question_needs_words_and_not_too_many()
    {
        Assert.NotNull(PredictionRules.Problem(null, PredictionKind.YesNo, []));
        Assert.NotNull(PredictionRules.Problem("  ", PredictionKind.YesNo, []));
        Assert.NotNull(PredictionRules.Problem(new string('a', PredictionRules.MaxTextLength + 1), PredictionKind.YesNo, []));
        Assert.Null(PredictionRules.Problem(new string('a', PredictionRules.MaxTextLength), PredictionKind.YesNo, []));
    }

    [Fact]
    public void A_pick_one_question_needs_two_to_ten_options_of_a_sensible_length()
    {
        Assert.NotNull(PredictionRules.Problem("Who?", PredictionKind.PickOne, ["Ada"]));
        Assert.Null(PredictionRules.Problem("Who?", PredictionKind.PickOne, ["Ada", "Bob"]));
        Assert.NotNull(PredictionRules.Problem("Who?", PredictionKind.PickOne, [.. Enumerable.Range(0, PredictionRules.MaxOptions + 1).Select(i => $"Option {i}")]));
        Assert.NotNull(PredictionRules.Problem("Who?", PredictionKind.PickOne, ["Ada", new string('b', PredictionRules.MaxOptionLength + 1)]));
        // The other kinds have none to count.
        Assert.Null(PredictionRules.Problem("How many?", PredictionKind.Number, []));
    }

    [Fact]
    public void A_league_opens_before_its_episode_airs_and_locks_when_it_does()
    {
        Assert.True(PredictionRules.CanOpen(Now.AddMinutes(1), Now));
        Assert.False(PredictionRules.CanOpen(Now, Now));
        Assert.False(PredictionRules.CanOpen(null, Now));

        Assert.False(PredictionRules.IsLocked(Now.AddMinutes(1), Now));
        Assert.True(PredictionRules.IsLocked(Now, Now));
        Assert.True(PredictionRules.IsLocked(Now.AddDays(-1), Now));
        // An episode that lost its air date isn't locked.
        Assert.False(PredictionRules.IsLocked(null, Now));
        // Once an answer has been said, a later or lost air time doesn't reopen it.
        Assert.True(PredictionRules.IsLocked(Now.AddDays(7), Now, answerSaid: true));
        Assert.True(PredictionRules.IsLocked(null, Now, answerSaid: true));
    }

    [Theory]
    [InlineData(PredictionKind.YesNo, 10, "yes", "Yes ", 10)]
    [InlineData(PredictionKind.YesNo, 10, "yes", "no", 0)]
    [InlineData(PredictionKind.PickOne, 15, "Ada", "ada", 15)]
    [InlineData(PredictionKind.PickOne, 15, "Ada", "Bob", 0)]
    [InlineData(PredictionKind.Number, 15, "3", "3", 15)]
    [InlineData(PredictionKind.Number, 15, "3", "4", 8)]
    [InlineData(PredictionKind.Number, 15, "3", "2", 8)]
    [InlineData(PredictionKind.Number, 15, "3", "5", 0)]
    [InlineData(PredictionKind.Number, 15, "3", "three", 0)]
    [InlineData(PredictionKind.Number, 15, "3", null, 0)]
    [InlineData(PredictionKind.YesNo, 10, null, "yes", 0)]
    // A near miss is never worth more than being right.
    [InlineData(PredictionKind.Number, 5, "3", "4", 5)]
    public void A_prediction_scores_against_the_answer(PredictionKind kind, int points, string? answer, string? prediction, int expected) =>
        Assert.Equal(expected, PredictionRules.Score(kind, points, answer, prediction));

    [Fact]
    public void A_finale_is_the_last_episode_of_its_shows_season()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        (Guid Show, int Season, int Number)[] episodes = [(a, 1, 1), (a, 1, 2), (a, 2, 1), (b, 1, 8), (b, 1, 7)];

        var finales = PredictionRules.Finales(episodes, e => e.Show, e => e.Season, e => e.Number);

        Assert.Equal([(a, 1, 2), (a, 2, 1), (b, 1, 8)], finales.OrderBy(e => e.Show == a ? 0 : 1).ThenBy(e => e.Season));
    }

    [Theory]
    [InlineData(PredictionKind.YesNo, " Yes ", "yes")]
    [InlineData(PredictionKind.YesNo, "NO", "no")]
    [InlineData(PredictionKind.YesNo, "maybe", null)]
    [InlineData(PredictionKind.PickOne, "helly", "Helly")]
    [InlineData(PredictionKind.PickOne, "Irving", null)]
    [InlineData(PredictionKind.Number, "007", "7")]
    [InlineData(PredictionKind.Number, "0", "0")]
    [InlineData(PredictionKind.Number, "9999", "9999")]
    [InlineData(PredictionKind.Number, "10000", null)]
    [InlineData(PredictionKind.Number, "-1", null)]
    [InlineData(PredictionKind.Number, "2.5", null)]
    [InlineData(PredictionKind.Number, "two", null)]
    [InlineData(PredictionKind.YesNo, "", null)]
    [InlineData(PredictionKind.YesNo, null, null)]
    public void An_answer_is_kept_one_way_or_isnt_an_answer(PredictionKind kind, string? raw, string? kept) =>
        Assert.Equal(kept, PredictionRules.Answer(kind, ["Mark", "Helly"], raw));

    private static readonly DateTime Proposed = Now.UtcDateTime;

    [Fact]
    public void Nothing_is_settled_before_someone_says_an_answer() =>
        Assert.Null(PredictionRules.Settle([], watched: 3, null, Proposed.AddDays(5)));

    [Fact]
    public void Two_who_agree_and_are_most_of_those_who_watched_settle_it_at_once()
    {
        Assert.Equal("yes", PredictionRules.Settle(["yes", "Yes"], watched: 3, Proposed, Proposed)?.Answer);
        Assert.Equal("yes", PredictionRules.Settle(["yes", "yes"], watched: 2, Proposed, Proposed)?.Answer);
        // Half isn't most.
        Assert.Null(PredictionRules.Settle(["yes", "yes"], watched: 4, Proposed, Proposed));
        Assert.Null(PredictionRules.Settle(["yes", "yes", "no", "no"], watched: 4, Proposed, Proposed));
    }

    [Fact]
    public void Nobody_settles_a_question_alone_before_the_wait_is_over()
    {
        Assert.Null(PredictionRules.Settle(["yes"], watched: 1, Proposed, Proposed.AddHours(23)));
        Assert.Equal("yes", PredictionRules.Settle(["yes"], watched: 1, Proposed, Proposed + PredictionRules.SettleWait)?.Answer);
    }

    [Fact]
    public void After_the_wait_the_answer_most_gave_stands_and_a_tie_leaves_none()
    {
        var after = Proposed + PredictionRules.SettleWait;

        Assert.Equal("no", PredictionRules.Settle(["yes", "no", "no", "3"], watched: 6, Proposed, after)?.Answer);
        var tie = PredictionRules.Settle(["yes", "no"], watched: 2, Proposed, after);
        Assert.NotNull(tie);
        Assert.Null(tie.Answer);
    }

    [Theory]
    [InlineData(false, 3, 0, 0, "open")]
    [InlineData(true, 3, 0, 0, "locked")]
    [InlineData(true, 3, 1, 0, "settling")]
    [InlineData(true, 3, 3, 2, "settling")]
    [InlineData(true, 3, 3, 3, "scored")]
    // With nothing to settle there is nothing to score.
    [InlineData(true, 0, 0, 0, "locked")]
    public void A_league_is_open_locked_settling_or_scored(bool locked, int questions, int proposed, int settled, string state) =>
        Assert.Equal(state, PredictionRules.State(locked, questions, proposed, settled));

    [Fact]
    public void Members_are_reminded_within_a_day_of_a_lock_that_hasnt_come()
    {
        Assert.False(PredictionRules.LocksSoon(Now.AddHours(25), Now));
        Assert.True(PredictionRules.LocksSoon(Now.AddHours(24), Now));
        Assert.True(PredictionRules.LocksSoon(Now.AddMinutes(1), Now));
        Assert.False(PredictionRules.LocksSoon(Now, Now));
        Assert.False(PredictionRules.LocksSoon(null, Now));
    }

    [Fact]
    public void A_league_opened_inside_that_day_has_nothing_to_remind_of()
    {
        Assert.True(PredictionRules.WorthReminding(Now.UtcDateTime, Now.AddHours(25)));
        Assert.False(PredictionRules.WorthReminding(Now.UtcDateTime, Now.AddHours(24)));
        Assert.False(PredictionRules.WorthReminding(Now.UtcDateTime, Now.AddHours(2)));
    }
}
