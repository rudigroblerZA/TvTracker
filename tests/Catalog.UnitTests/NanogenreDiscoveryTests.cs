using Catalog.SyncWorker.Nanogenres;

namespace Catalog.UnitTests;

/// <summary>
/// Nanogenres found in small catalogs made for the purpose: which shows group, what a group is called, and which
/// groups aren't nanogenres at all. A show's embedding here is a direction chosen so that how far apart two shows are
/// is known: shows <see cref="Around"/> one centre are alike, and each show <see cref="Apart"/> is unlike every other.
/// </summary>
public class NanogenreDiscoveryTests
{
    /// <summary>
    /// The model the cut was tuned with, so an embedding's distance counts as it is.
    /// </summary>
    private const double Tuned = 0.38;

    private const int Dimensions = 256;
    private int axes;

    private int NewAxis() => axes++;

    private static float[] Unit(params (int Axis, double Weight)[] parts)
    {
        var vector = new float[Dimensions];
        var length = Math.Sqrt(parts.Sum(p => p.Weight * p.Weight));
        foreach (var (axis, weight) in parts)
        {
            vector[axis] = (float)(weight / length);
        }
        return vector;
    }

    /// <summary>
    /// An embedding unlike every other.
    /// </summary>
    private float[] Apart() => Unit((NewAxis(), 1));

    /// <summary>
    /// An embedding near a centre: two of them are <paramref name="alike"/> alike (1 is the same text, 0 nothing in
    /// common), so their distance is 1 - alike.
    /// </summary>
    private float[] Around(int centre, double alike = 0.9) => Unit((centre, Math.Sqrt(alike)), (NewAxis(), Math.Sqrt(1 - alike)));

    private static NanogenreShow Show(float[]? embedding, string genres, string? kind = "scripted") =>
        new(Guid.NewGuid(), genres.Split('|', StringSplitOptions.RemoveEmptyEntries), kind is null ? ["english"] : [kind, "english"], embedding);

    private List<NanogenreShow> Alike(int count, string genres, string? kind = "scripted", double alike = 0.9)
    {
        var centre = NewAxis();
        return Enumerable.Range(0, count).Select(_ => Show(Around(centre, alike), genres, kind)).ToList();
    }

    private List<NanogenreShow> Unalike(int count, string genres, string? kind = "scripted") =>
        Enumerable.Range(0, count).Select(_ => Show(Apart(), genres, kind)).ToList();

    private static List<DiscoveredNanogenre> Discover(params IEnumerable<NanogenreShow>[] shows) =>
        NanogenreDiscovery.Discover(shows.SelectMany(s => s).ToList(), Tuned);

    // --- Clusters -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Shows_alike_in_text_and_kind_are_a_nanogenre_named_for_what_they_share()
    {
        var medical = Alike(3, "Drama|Medical");
        var others = Unalike(3, "Drama");

        var found = Assert.Single(Discover(others.Take(1), medical, others.Skip(1)));

        Assert.Equal(("medical-drama", "Medical drama", "cluster"), (found.Slug, found.Name, found.Source));
        // In the catalog's order.
        Assert.Equal(medical.Select(s => s.ShowId), found.ShowIds);
    }

    [Fact]
    public void An_empty_catalog_or_a_single_show_has_no_nanogenres()
    {
        Assert.Empty(Discover());
        Assert.Empty(Discover(Alike(1, "Drama|Medical")));
    }

    [Fact]
    public void A_group_with_no_specific_genre_in_common_has_no_name_and_isnt_one()
    {
        Assert.Empty(Discover(Alike(4, "Drama")));
        // One of three being a medical drama isn't most of them.
        Assert.Empty(Discover(Alike(3, "Drama").Select((s, i) => i == 0 ? s with { Genres = ["Drama", "Medical"] } : s)));
    }

    [Theory]
    [InlineData("Horror|Supernatural", "scripted", "Supernatural horror")]
    [InlineData("Thriller|Espionage", "scripted", "Spy thriller")]
    [InlineData("Drama|Science-Fiction", "scripted", "Sci-fi drama")]
    // A comedy first, whatever else it is.
    [InlineData("Drama|Comedy|Romance", "scripted", "Romantic comedy")]
    [InlineData("Drama|Mystery", "scripted", "Mystery drama")]
    // The kind of programme is the base for what isn't scripted.
    [InlineData("Food", "reality", "Cooking reality")]
    [InlineData("Nature", "documentary", "Nature documentary")]
    [InlineData("Music", "game show", "Music game show")]
    [InlineData("Comedy|Children", "scripted", "Kids' comedy")]
    // Anime is its own base, and isn't called animated.
    [InlineData("Anime|Fantasy", "animation", "Fantasy anime")]
    public void A_group_is_named_by_its_specific_genre_on_its_base(string genres, string kind, string name)
    {
        var found = Assert.Single(Discover(Alike(3, genres, kind)));

        Assert.Equal((name, NanogenreDiscovery.Slug(name)), (found.Name, found.Slug));
    }

    [Fact]
    public void A_mystery_thriller_says_nothing_a_thriller_doesnt()
    {
        Assert.Empty(Discover(Alike(3, "Thriller|Mystery")));
    }

    [Fact]
    public void Animated_shows_are_called_animated()
    {
        var found = Assert.Single(Discover(Alike(3, "Comedy|Family", "animation")));

        Assert.Equal(("Animated family comedy", "animated-family-comedy", "cluster"), (found.Name, found.Slug, found.Source));
    }

    [Fact]
    public void Animated_comedies_with_nothing_more_in_common_are_still_a_group_and_other_animation_isnt()
    {
        Assert.Equal("Animated comedy", Assert.Single(Discover(Alike(3, "Comedy", "animation"))).Name);
        Assert.Empty(Discover(Alike(3, "Drama", "animation")));
        Assert.Empty(Discover(Alike(3, "Comedy")));
    }

    [Fact]
    public void Of_two_shared_genres_the_rarer_in_the_catalog_names_the_group()
    {
        var hospitalCrime = Alike(3, "Drama|Crime|Medical");
        // Crime dramas are everywhere, and too many to be a nanogenre of their own.
        var crime = Unalike(16, "Drama|Crime");

        var found = Assert.Single(Discover(hospitalCrime, crime));

        Assert.Equal("Medical drama", found.Name);
        Assert.Equal(hospitalCrime.Select(s => s.ShowId), found.ShowIds);
    }

    [Fact]
    public void Two_groups_that_could_only_have_the_same_name_are_one_nanogenre()
    {
        var one = Alike(3, "Drama|Medical");
        var other = Alike(3, "Drama|Medical");

        var found = Assert.Single(Discover(one, other));

        Assert.Equal(("Medical drama", "cluster"), (found.Name, found.Source));
        Assert.Equal(one.Concat(other).Select(s => s.ShowId), found.ShowIds);
    }

    [Fact]
    public void A_second_group_with_two_genres_in_common_takes_the_name_of_both()
    {
        var one = Alike(3, "Drama|Medical|Crime");
        var other = Alike(3, "Drama|Medical|Crime");

        var found = Discover(one, other);

        // By name; "Crime drama" itself isn't added, half of it being in a group already.
        Assert.Equal(["Crime medical drama", "Medical drama"], found.Select(n => n.Name));
        Assert.Equal(other.Select(s => s.ShowId), found[0].ShowIds);
        Assert.Equal(one.Select(s => s.ShowId), found[1].ShowIds);
    }

    [Fact]
    public void A_show_as_close_to_a_second_group_as_its_own_members_are_is_in_both()
    {
        // Two loose groups about different things, and a show about both: it sits nearer each group's shows than they
        // sit to one another.
        var (hospital, court) = (NewAxis(), NewAxis());
        var hospitals = Enumerable.Range(0, 3).Select(_ => Show(Unit((hospital, 0.65), (NewAxis(), 0.76)), "Drama|Medical|Legal")).ToList();
        var courts = Enumerable.Range(0, 3).Select(_ => Show(Unit((court, 0.65), (NewAxis(), 0.76)), "Drama|Medical|Legal")).ToList();
        var both = Show(Unit((hospital, 1), (court, 1)), "Drama|Medical|Legal");

        var found = Discover(hospitals, courts, [both]);

        Assert.Equal(2, found.Count);
        Assert.All(found, n => Assert.Contains(both.ShowId, n.ShowIds));
        Assert.All(found, n => Assert.Equal(4, n.ShowIds.Count));
        Assert.All(hospitals.Concat(courts), s => Assert.Single(found, n => n.ShowIds.Contains(s.ShowId)));
    }

    [Fact]
    public void A_group_of_over_thirty_is_split_more_tightly()
    {
        // Two sets of sixteen, near enough to each other to group at the first cut and not at the next.
        var (first, lean) = (NewAxis(), NewAxis());
        float[] Near(bool second) => second
            ? Unit((first, Math.Sqrt(0.9) * 0.444), (lean, Math.Sqrt(0.9) * Math.Sqrt(1 - 0.444 * 0.444)), (NewAxis(), Math.Sqrt(0.1)))
            : Unit((first, Math.Sqrt(0.9)), (NewAxis(), Math.Sqrt(0.1)));
        var one = Enumerable.Range(0, 16).Select(_ => Show(Near(false), "Drama|Medical|Crime")).ToList();
        var other = Enumerable.Range(0, 16).Select(_ => Show(Near(true), "Drama|Medical|Crime")).ToList();

        var found = Discover(one, other);

        Assert.Equal(2, found.Count);
        Assert.Equal(one.Select(s => s.ShowId), found.Single(n => n.Name == "Medical drama").ShowIds);
        Assert.Equal(other.Select(s => s.ShowId), found.Single(n => n.Name == "Crime medical drama").ShowIds);
    }

    [Fact]
    public void Thirty_alike_stay_one_group()
    {
        var found = Assert.Single(Discover(Alike(30, "Drama|Medical")));

        Assert.Equal(30, found.ShowIds.Count);
    }

    [Fact]
    public void A_model_that_spreads_its_distances_wider_has_them_scaled_to_the_tuned_one()
    {
        // Too far apart to group by the tuned model's measure: they are a nanogenre only as a small genre pairing.
        var shows = Alike(3, "Drama|Legal", alike: 0.2);

        Assert.Equal("genres", Assert.Single(NanogenreDiscovery.Discover(shows, Tuned)).Source);
        // A model whose distances run twice as wide puts the same shows half as far apart.
        Assert.Equal("cluster", Assert.Single(NanogenreDiscovery.Discover(shows, Tuned * 2)).Source);
    }

    // --- Small genre pairings -------------------------------------------------------------------------------------------

    [Fact]
    public void Two_shows_sharing_an_uncommon_pairing_are_a_nanogenre_though_they_dont_cluster()
    {
        var sportsComedies = Unalike(2, "Comedy|Sports");
        var lone = Unalike(1, "Comedy|Western");

        var found = Assert.Single(Discover(sportsComedies, lone, Unalike(2, "Comedy")));

        Assert.Equal(("sports-comedy", "Sports comedy", "genres"), (found.Slug, found.Name, found.Source));
        Assert.Equal(sportsComedies.Select(s => s.ShowId), found.ShowIds);
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void A_pairing_of_more_than_fifteen_shows_isnt_nano(int shows, bool nanogenre)
    {
        var found = Discover(Unalike(shows, "Drama|Crime"));

        Assert.Equal(nanogenre ? ["Crime drama"] : [], found.Select(n => n.Name));
    }

    [Fact]
    public void A_pairing_a_cluster_already_covers_isnt_listed_again()
    {
        var clustered = Alike(3, "Comedy|Family", "animation");
        // One more family comedy elsewhere: the pairing has four shows, three of them the animated group's.
        var found = Discover(clustered, Unalike(1, "Comedy|Family"));

        Assert.Equal(["Animated family comedy"], found.Select(n => n.Name));
    }

    [Fact]
    public void Shows_not_embedded_yet_cant_cluster_and_still_count_for_pairings()
    {
        var legal = Enumerable.Range(0, 3).Select(_ => Show(null, "Drama|Legal")).ToList();

        var found = Assert.Single(Discover(legal, Unalike(1, "Drama")));

        Assert.Equal(("Legal drama", "genres"), (found.Name, found.Source));
        Assert.Equal(legal.Select(s => s.ShowId), found.ShowIds);
    }

    [Fact]
    public void Nanogenres_come_in_order_of_name()
    {
        var found = Discover(Unalike(2, "Comedy|Western"), Alike(3, "Drama|Medical"), Unalike(2, "Drama|Legal"), Unalike(2, "Comedy|Sports"));

        Assert.Equal(["Legal drama", "Medical drama", "Sports comedy", "Western comedy"], found.Select(n => n.Name));
    }

    [Fact]
    public void A_show_with_no_genres_or_kind_is_in_nothing()
    {
        // The same text, even: with nothing to say what kind of show each is, they don't group.
        var same = Apart();
        var bare = Enumerable.Range(0, 3).Select(_ => Show(same, "", kind: null)).ToList();

        Assert.Empty(Discover(bare, Alike(2, "Drama")));
    }
}
