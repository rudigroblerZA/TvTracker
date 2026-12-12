using Social.API.Picks;

namespace Social.IntegrationTests;

/// <summary>
/// The rules of a pick round by themselves: ranking, the winner, when everyone has voted, and ideas.
/// </summary>
public sealed class PickRulesTests
{
    private static readonly DateTime At = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a"), B = Guid.Parse("00000000-0000-0000-0000-00000000000b"),
        C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    private static PickRules.Candidate Show(Guid id, int yes = 0, int maybe = 0, int no = 0, int listedBy = 0, int minute = 0) =>
        new(id, yes, maybe, no, listedBy, At.AddMinutes(minute));

    [Fact]
    public void A_yes_counts_double_a_maybe()
    {
        var ranked = PickRules.Rank([Show(A, maybe: 3), Show(B, yes: 2)]);

        Assert.Equal([B, A], ranked.Select(c => c.ShowId));
        Assert.Equal(4, ranked[0].Points);
    }

    [Fact]
    public void Ties_go_to_fewer_against_then_more_lists_then_the_earlier_suggestion()
    {
        Assert.Equal([A, B], PickRules.Rank([Show(B, yes: 1, no: 2), Show(A, yes: 1, no: 1)]).Select(c => c.ShowId));
        Assert.Equal([A, B], PickRules.Rank([Show(B, yes: 1, listedBy: 1), Show(A, yes: 1, listedBy: 3)]).Select(c => c.ShowId));
        Assert.Equal([A, B], PickRules.Rank([Show(B, yes: 1, minute: 5), Show(A, yes: 1, minute: 1)]).Select(c => c.ShowId));
    }

    [Fact]
    public void A_round_nobody_wanted_anything_in_has_no_winner()
    {
        Assert.Null(PickRules.Winner([]));
        Assert.Null(PickRules.Winner(PickRules.Rank([Show(A, no: 3)])));
        Assert.Equal(A, PickRules.Winner(PickRules.Rank([Show(A, maybe: 1), Show(B, no: 2)])));
    }

    [Fact]
    public void A_round_is_settled_once_each_member_has_suggested_and_voted_on_each_suggestion()
    {
        string[] members = ["ada", "bob"];

        Assert.False(PickRules.Settled(members, [A, B], members, [("ada", A), ("ada", B), ("bob", A)]));
        Assert.True(PickRules.Settled(members, [A, B], members, [("ada", A), ("ada", B), ("bob", A), ("bob", B)]));
        // Bob has voted on all there is, but hasn't suggested anything yet: his vote doesn't end the round under him.
        Assert.False(PickRules.Settled(members, [A], ["ada"], [("ada", A), ("bob", A)]));
        // Someone who left, and a show no longer suggested, count for nothing; what they suggested still stands.
        Assert.False(PickRules.Settled(members, [A], members, [("ada", A), ("cy", A), ("bob", B)]));
        Assert.True(PickRules.Settled(members, [A, B], ["ada", "bob", "cy"], [("ada", A), ("ada", B), ("bob", A), ("bob", B)]));
        // Nothing to vote on, or nobody to vote with.
        Assert.False(PickRules.Settled(members, [], [], []));
        // Everyone passed: nothing to vote on, and nobody to wait for.
        Assert.True(PickRules.Settled(members, [], members, []));
        Assert.False(PickRules.Settled(members, [], ["ada"], []));
        Assert.False(PickRules.Settled(["ada"], [A], ["ada"], [("ada", A)]));
        // How many are through, for the round's "1 of 2 have voted on everything": someone who left doesn't count.
        Assert.Equal(1, PickRules.VotedOnEverything(members, [A, B], [("ada", A), ("ada", B), ("bob", A), ("cy", A), ("cy", B)]));
    }

    [Fact]
    public void A_round_is_due_from_its_closing_time_and_never_without_one()
    {
        Assert.False(PickRules.Due(null, At));
        Assert.False(PickRules.Due(At.AddMinutes(1), At));
        Assert.True(PickRules.Due(At, At));
    }

    [Fact]
    public void Ideas_are_on_several_lists_started_by_nobody_and_not_yet_suggested()
    {
        (string, Guid)[] listed = [("ada", A), ("bob", A), ("cy", A), ("ada", B), ("bob", B), ("ada", C)];

        Assert.Equal([(A, 3), (B, 2)], PickRules.Ideas(listed, new HashSet<Guid>(), new HashSet<Guid>()));
        Assert.Equal([(B, 2)], PickRules.Ideas(listed, new HashSet<Guid> { A }, new HashSet<Guid>()));
        Assert.Equal([(A, 3)], PickRules.Ideas(listed, new HashSet<Guid>(), new HashSet<Guid> { B }));
    }

    [Theory]
    [InlineData("yes", 2)]
    [InlineData(" Maybe ", 1)]
    [InlineData("NO", 0)]
    [InlineData("perhaps", null)]
    [InlineData(null, null)]
    public void A_vote_is_yes_maybe_or_no(string? vote, int? value) => Assert.Equal(value, PickRules.Value(vote));
}
