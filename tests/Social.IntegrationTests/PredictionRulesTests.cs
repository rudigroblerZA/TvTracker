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
}
