namespace Analytics.UnitTests;

/// <summary>
/// How much one of a user's shows counts towards their taste: a follow is 1, every 10 episodes watched another 1 (up to
/// 20 episodes), and a rating scales it, 5 stars doubling it and 2 stars or fewer removing it.
/// </summary>
public class ForYouWeightTests
{
    private static ShowSignal Signal(bool followed = false, int episodes = 0, int? rating = null) => new(Guid.NewGuid(), followed, episodes, rating);

    [Fact]
    public void Follows_and_episodes_add_up()
    {
        Assert.Equal(1, ForYou.Weight(Signal(followed: true)), 6);
        Assert.Equal(2, ForYou.Weight(Signal(followed: true, episodes: 10)), 6);
        Assert.Equal(0.5, ForYou.Weight(Signal(episodes: 5)), 6);
    }

    [Fact]
    public void Episodes_count_up_to_twenty()
    {
        Assert.Equal(ForYou.Weight(Signal(followed: true, episodes: 20)),
            ForYou.Weight(Signal(followed: true, episodes: 200)), 6);
    }

    [Fact]
    public void A_rating_scales_the_weight()
    {
        Assert.Equal(2, ForYou.Weight(Signal(followed: true, rating: 5)), 6);
        Assert.Equal(2.0 / 3, ForYou.Weight(Signal(followed: true, rating: 3)), 6);
        Assert.Equal(0, ForYou.Weight(Signal(followed: true, rating: 2)), 6);
        Assert.True(ForYou.Weight(Signal(followed: true, rating: 1)) < 0);
    }

    [Fact]
    public void A_show_the_member_only_rated_is_not_picked_for_them()
    {
        static ShowCopy Show(string title) => new() { ShowId = Guid.NewGuid(), Title = title, Genres = ["Comedy"], Keywords = ["scripted"], Popularity = 50 };
        var (followed, rated, unseen) = (Show("Friends"), Show("Frasier"), Show("Cheers"));
        ShowSignal[] signals = [new(followed.ShowId, true, 0, null), new(rated.ShowId, false, 0, 5)];

        var picks = ForYou.Pick(signals, [followed, rated, unseen], new HashSet<Guid>(), new Dictionary<Guid, int>(),
            new ShowExtras(new Dictionary<Guid, Dictionary<string, double>>(), new Dictionary<Guid, List<string>>()), 10);

        Assert.Equal([unseen.ShowId], picks.Select(p => p.ShowId));
    }
}
