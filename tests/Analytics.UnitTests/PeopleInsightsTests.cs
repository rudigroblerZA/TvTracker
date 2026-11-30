using static Analytics.UnitTests.Build;

namespace Analytics.UnitTests;

/// <summary>
/// The actor insights' rules: which credits count, their shows' ratings and years, who is a frequent co-star, and
/// when the number of followers shows.
/// </summary>
public class PeopleInsightsTests
{
    private static readonly DateTime Computed = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<Guid, ShowCopy> shows = [];
    private readonly List<CastCopy> cast = [];
    private readonly Dictionary<Guid, RunFacts> runs = [];
    private readonly List<(Guid ShowId, string UserId)> follows = [];

    private ShowCopy AShow(string title, double? rating = 8.0, double popularity = 50)
    {
        var show = Show(rating: rating);
        show.Title = title;
        show.Popularity = popularity;
        show.PosterUrl = $"https://posters.test/{title}.jpg";
        shows[show.ShowId] = show;
        return show;
    }

    private void Credit(Guid? person, ShowCopy show, string? character = null, int order = 0, string? name = null) =>
        cast.Add(new CastCopy { ShowId = show.ShowId, PersonId = person, PersonName = name ?? $"Actor {person}", Character = character, Order = order });

    private List<PersonInsights> Insights() =>
        PeopleInsights.Insights(shows, cast, follows.ToLookup(f => f.ShowId, f => f.UserId), runs, Computed);

    private PersonInsights InsightsOf(Guid person) => Insights().Single(p => p.PersonId == person);

    [Fact]
    public void An_actors_shows_come_most_popular_first_with_the_average_and_the_best_of_the_rated_ones()
    {
        var ana = Guid.NewGuid();
        var quiet = AShow("Quiet", 8.0, 10);
        var popular = AShow("Popular", 9.0, 90);
        var unrated = AShow("Unrated", null, 50);
        var middling = AShow("Middling", 7.1, 30);
        Credit(ana, quiet, "Q", name: "Ana");
        Credit(ana, popular, "P");
        Credit(ana, unrated, "U");
        Credit(ana, middling, "M");

        var insights = InsightsOf(ana);

        Assert.Equal((ana, "Ana", Computed, 4), (insights.PersonId, insights.Name, insights.ComputedAtUtc, insights.ShowCount));
        // 24.1 over the three rated shows, to two decimals.
        Assert.Equal(8.03, insights.AverageShowRating);
        Assert.Equal(new PersonShow(popular.ShowId, "Popular", popular.PosterUrl, 9.0, "P"), insights.BestShow);
        Assert.Empty(insights.FrequentCoStars);
    }

    [Fact]
    public void An_actor_with_no_rated_show_has_no_average_and_no_best_show()
    {
        var ana = Guid.NewGuid();
        Credit(ana, AShow("Unrated", null));

        var insights = InsightsOf(ana);

        Assert.Equal((1, null, null), (insights.ShowCount, insights.AverageShowRating, insights.BestShow));
    }

    [Fact]
    public void Credits_without_a_person_id_or_on_a_show_outside_the_catalog_dont_count_and_two_parts_in_a_show_are_one_show()
    {
        var ana = Guid.NewGuid();
        var show = AShow("Show");
        var gone = Show();
        Credit(ana, show, "First part");
        Credit(ana, show, "Second part");
        Credit(ana, gone);
        Credit(null, show, name: "Someone without an id");

        var insights = Assert.Single(Insights());

        Assert.Equal((ana, 1, 8.0, "First part"), (insights.PersonId, insights.ShowCount, insights.AverageShowRating, insights.BestShow!.Character));
    }

    [Fact]
    public void Their_years_span_from_the_earliest_first_episode_to_the_latest_of_their_shows()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid();
        var early = AShow("Early");
        var late = AShow("Late");
        var unaired = AShow("Unaired");
        var notRun = AShow("Not in this run");
        runs[early.ShowId] = new RunFacts(2, 16, 720, new(2010, 3, 1, 0, 0, 0, TimeSpan.Zero), new(2012, 5, 1, 0, 0, 0, TimeSpan.Zero), null);
        runs[late.ShowId] = new RunFacts(2, 16, 720, new(2015, 3, 1, 0, 0, 0, TimeSpan.Zero), new(2020, 5, 1, 0, 0, 0, TimeSpan.Zero), null);
        runs[unaired.ShowId] = new RunFacts(0, 0, 0, null, null, null);
        Credit(ana, late);
        Credit(ana, early);
        Credit(ana, unaired);
        Credit(ana, notRun);
        Credit(ben, unaired);
        Credit(ben, notRun);

        Assert.Equal((2010, 2020), (InsightsOf(ana).FirstYear, InsightsOf(ana).LastYear));
        Assert.Equal((null, null), (InsightsOf(ben).FirstYear, InsightsOf(ben).LastYear));
    }

    [Theory]
    [InlineData(4, null)]
    [InlineData(5, 5)]
    public void Followers_are_our_users_following_any_of_their_shows_counted_once_and_shown_from_five(int users, int? shown)
    {
        var ana = Guid.NewGuid();
        var one = AShow("One");
        var two = AShow("Two");
        var notTheirs = AShow("Not theirs");
        Credit(ana, one);
        Credit(ana, two);
        foreach (var user in Enumerable.Range(0, users).Select(u => $"user-{u}"))
        {
            // Everyone follows the first; all but one follow the second as well.
            follows.Add((one.ShowId, user));
            if (user != "user-0")
            {
                follows.Add((two.ShowId, user));
            }
        }
        follows.AddRange(Enumerable.Range(0, 9).Select(u => (notTheirs.ShowId, $"other-{u}")));

        Assert.Equal(shown, InsightsOf(ana).Followers);
    }

    [Fact]
    public void A_frequent_co_star_shares_two_shows_most_shared_first_then_the_higher_billed()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid(), cy = Guid.NewGuid(), dee = Guid.NewGuid(), eve = Guid.NewGuid();
        var popular = AShow("Popular", popularity: 90);
        var middling = AShow("Middling", popularity: 50);
        var quiet = AShow("Quiet", popularity: 10);
        foreach (var show in new[] { quiet, popular, middling })
        {
            Credit(ana, show, "Lead");
            Credit(ben, show, $"Ben in {show.Title}", order: 5, name: "Ben");
        }
        Credit(cy, popular, order: 1);
        Credit(cy, middling, order: 3);
        Credit(dee, quiet, order: 2);
        Credit(dee, middling, order: 0);
        // One show together isn't frequent.
        Credit(eve, popular, order: 0);

        var coStars = InsightsOf(ana).FrequentCoStars;

        // Ben shares three; of Cy and Dee with two each, Dee's best billing is higher.
        Assert.Equal([ben, dee, cy], coStars.Select(c => c.PersonId));
        Assert.Equal("Ben", coStars[0].Name);
        // The shared shows in the order of the actor's own, with the co-star's part in each.
        Assert.Equal([("Popular", "Ben in Popular"), ("Middling", "Ben in Middling"), ("Quiet", "Ben in Quiet")],
            coStars[0].SharedShows.Select(s => (s.Title, s.Character)));
        Assert.Equal(["Middling", "Quiet"], coStars[1].SharedShows.Select(s => s.Title));
        Assert.Equal((middling.ShowId, middling.PosterUrl, middling.ExternalRating),
            (coStars[1].SharedShows[0].ShowId, coStars[1].SharedShows[0].PosterUrl, coStars[1].SharedShows[0].Rating));
    }

    [Fact]
    public void Two_parts_in_the_same_show_dont_make_a_co_star()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid();
        var show = AShow("Show");
        Credit(ana, show);
        Credit(ben, show, "First part");
        Credit(ben, show, "Second part");

        Assert.Empty(InsightsOf(ana).FrequentCoStars);
    }

    [Fact]
    public void The_co_stars_stop_at_six()
    {
        var ana = Guid.NewGuid();
        var one = AShow("One");
        var two = AShow("Two");
        Credit(ana, one);
        Credit(ana, two);
        var others = Enumerable.Range(0, PeopleInsights.CoStarsPerPerson + 2).Select(_ => Guid.NewGuid()).ToList();
        // Billed in reverse, so the last ones are the six kept.
        foreach (var (other, i) in others.Select((o, i) => (o, i)))
        {
            Credit(other, one, order: 100 - i);
            Credit(other, two, order: 100 - i);
        }

        var coStars = InsightsOf(ana).FrequentCoStars;

        Assert.Equal(others.AsEnumerable().Reverse().Take(6), coStars.Select(c => c.PersonId));
    }
}
