namespace Analytics.UnitTests;

/// <summary>
/// What a member is picked first: shows to their taste, the well-rated and well-known ones of those ahead of the ones
/// hardly anyone has seen.
/// </summary>
public class ForYouPicksTests
{
    private static ShowCopy Show(string title, string[] genres, double? rating, double popularity = 90) =>
        new() { ShowId = Guid.NewGuid(), Title = title, Genres = [.. genres], Keywords = ["scripted", "english"], ExternalRating = rating, Popularity = popularity };

    private static List<string> Picks(ShowCopy[] followed, params ShowCopy[] others) =>
        [.. ForYou.Pick([.. followed.Select(s => new ShowSignal(s.ShowId, true, 20, null))], [.. followed, .. others], new HashSet<Guid>(),
            new Dictionary<Guid, int>(), ShowExtras.None, 10).Select(p => others.Single(s => s.ShowId == p.ShowId).Title)];

    [Fact]
    public void Of_two_shows_alike_the_better_rated_comes_first_and_one_nobody_rated_after_a_good_one()
    {
        var succession = Show("Succession", ["Drama", "Family"], 7.5);

        Assert.Equal(["The Crown", "The Golden Cage", "Frisco King"], Picks([succession],
            Show("Frisco King", ["Drama"], 2.4), Show("The Golden Cage", ["Drama"], null), Show("The Crown", ["Drama"], 8.4)));
    }

    [Fact]
    public void A_show_that_is_only_a_drama_doesnt_beat_a_well_rated_one_with_more_to_say()
    {
        var followed = new[] { Show("Succession", ["Drama", "Family"], 7.5), Show("Severance", ["Drama", "Science-Fiction", "Mystery"], 7.7) };

        Assert.Equal(["For All Mankind", "The Golden Cage"], Picks(followed,
            Show("The Golden Cage", ["Drama"], null, 83), Show("For All Mankind", ["Drama", "Science-Fiction"], 7.4, 100)));
    }

    [Fact]
    public void A_great_show_of_another_kind_doesnt_beat_one_to_the_members_taste()
    {
        Assert.Equal(["Amandaland", "Chernobyl"], Picks([Show("Ted Lasso", ["Comedy"], 8)],
            Show("Chernobyl", ["Drama", "History"], 9.3, 100), Show("Amandaland", ["Comedy"], null, 50)));
    }

    [Fact]
    public void Someone_new_gets_the_well_liked_of_the_popular_shows_first()
    {
        Assert.Equal(["Breaking Bad", "Frisco King", "Sleeper"], Picks([],
            Show("Sleeper", ["Drama"], 9, 20), Show("Frisco King", ["Drama"], 2.4, 99), Show("Breaking Bad", ["Drama"], 9.2, 98)));
    }

    [Fact]
    public void Standing_runs_from_nothing_to_one_and_a_show_nobody_rated_is_near_the_bottom()
    {
        Assert.Equal(1, ForYou.Standing(Show("", [], 9.2, 100)), 6);
        Assert.Equal(0, ForYou.Standing(Show("", [], 3, 0)), 6);
        Assert.InRange(ForYou.Standing(Show("", [], null, 0)), 0.05, 0.2);
    }
}
