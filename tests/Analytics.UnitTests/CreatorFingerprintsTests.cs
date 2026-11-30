using TvTracker.IntegrationEvents;
using static Analytics.UnitTests.Build;

namespace Analytics.UnitTests;

/// <summary>
/// The creator fingerprints' rules: who gets one, what makes a trait their signature, their range, and which shows
/// and creators match.
/// </summary>
public class CreatorFingerprintsTests
{
    private static readonly DateTime Computed = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);

    private const string DropsAtOnce = "Drops all at once";

    private readonly Dictionary<Guid, ShowCopy> shows = [];
    private readonly List<CreativeCopy> creatives = [];
    private readonly Dictionary<Guid, IReadOnlyDictionary<string, double>> dna = [];

    /// <summary>
    /// An unremarkable show's DNA (hour-long, every other trait in the middle), but for <paramref name="traits"/>.
    /// Six traits with a release, whose weights add up to 5.5.
    /// </summary>
    private static Dictionary<string, double> Dna(params (string Key, double Value)[] traits)
    {
        var dna = new Dictionary<string, double>
        {
            [DnaTraits.EpisodeLength] = 1,
            [DnaTraits.SeasonSize] = 0.5,
            [DnaTraits.RunLength] = 0.5,
            [DnaTraits.Era] = 0.5,
            [DnaTraits.Acclaim] = 0.5
        };
        foreach (var (key, value) in traits)
        {
            dna[key] = value;
        }
        return dna;
    }

    private static Dictionary<string, double> Dropped(params (string Key, double Value)[] traits) => Dna([(DnaTraits.Release, 1), .. traits]);

    /// <summary>
    /// A catalog show made by <paramref name="makers"/>; without <paramref name="traits"/> it has no DNA.
    /// </summary>
    private ShowCopy Made(string title, Dictionary<string, double>? traits, double popularity, params (Guid Id, string Role)[] makers)
    {
        var show = Show();
        show.Title = title;
        show.Popularity = popularity;
        shows[show.ShowId] = show;
        if (traits is not null)
        {
            dna[show.ShowId] = traits;
        }
        foreach (var (id, role) in makers)
        {
            Credit(id, show, role);
        }
        return show;
    }

    private void Credit(Guid person, ShowCopy show, string role = "Creator") =>
        creatives.Add(new CreativeCopy { ShowId = show.ShowId, PersonId = person, Name = $"Person {person:N}"[..12], Roles = [role] });

    private static (Guid Id, string Role) By(Guid person, string role = "Creator") => (person, role);

    private List<CreatorFingerprint> Fingerprints() => CreatorFingerprints.Fingerprints(shows, creatives, dna, Computed);

    private CreatorFingerprint FingerprintOf(Guid person) => Fingerprints().Single(f => f.PersonId == person);

    [Fact]
    public void A_fingerprint_is_for_whoever_created_or_developed_two_shows_with_DNA()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid(), cy = Guid.NewGuid(), dee = Guid.NewGuid(), eve = Guid.NewGuid();
        var quiet = Made("Quiet", Dna(), 10, By(ana), By(cy, "Executive Producer"));
        var popular = Made("Popular", Dna(), 90, By(ana, "Developer"), By(cy, "Executive Producer"));
        Made("Ben's only show", Dna(), 50, By(ben));
        Made("Dee's, with DNA", Dna(), 50, By(dee));
        Made("Dee's, without", null, 50, By(dee));
        Made("Eve's", Dna(), 50, By(eve));
        // A credit on a show the catalog doesn't have.
        creatives.Add(new CreativeCopy { ShowId = Guid.NewGuid(), PersonId = eve, Name = "Eve", Roles = ["Creator"] });
        dna[creatives[^1].ShowId] = Dna();

        var fingerprint = Assert.Single(Fingerprints());

        Assert.Equal((ana, creatives[0].Name, Computed), (fingerprint.PersonId, fingerprint.Name, fingerprint.ComputedAtUtc));
        // Most popular first.
        Assert.Equal([(popular.ShowId, "Popular"), (quiet.ShowId, "Quiet")], fingerprint.Shows.Select(s => (s.ShowId, s.Title)));
    }

    [Fact]
    public void The_fingerprint_averages_each_trait_that_at_least_two_of_their_shows_have()
    {
        var ana = Guid.NewGuid();
        Made("One", Dna((DnaTraits.SeasonSize, 0.1), (DnaTraits.Finales, 0.9)), 50, By(ana));
        Made("Two", Dna((DnaTraits.SeasonSize, 0.2), (DnaTraits.Pace, 0.4)), 50, By(ana));
        Made("Three", Dna((DnaTraits.SeasonSize, 0.2), (DnaTraits.Pace, 0.8)), 50, By(ana));

        var traits = FingerprintOf(ana).Traits;

        // To two decimals; only one show has finales, so the fingerprint has none.
        Assert.Equal(0.17, traits[DnaTraits.SeasonSize]);
        Assert.Equal(0.6, traits[DnaTraits.Pace]);
        Assert.Equal(1, traits[DnaTraits.EpisodeLength]);
        Assert.DoesNotContain(DnaTraits.Finales, traits.Keys);
    }

    [Theory]
    [InlineData(new[] { 1.0, 1.0 }, 2)]
    // Two of three is two thirds.
    [InlineData(new[] { 1.0, 1.0, 0.5 }, 2)]
    // Two of four isn't, though the average still leans that way.
    [InlineData(new[] { 1.0, 1.0, 0.5, 0.5 }, 0)]
    [InlineData(new[] { 1.0, 1.0, 1.0, 0.5 }, 3)]
    // Both lean the same way, but weekly is what a typical show is: not distinctive.
    [InlineData(new[] { 0.2, 0.2 }, 0)]
    // Distinctive on average needs a side: 0.65 is neither end.
    [InlineData(new[] { 0.7, 0.6 }, 0)]
    public void A_signature_trait_is_distinctive_on_average_and_two_thirds_of_their_shows_at_least_two_lean_that_way(double[] release, int agreeing)
    {
        var ana = Guid.NewGuid();
        foreach (var value in release)
        {
            Made("Show", Dna((DnaTraits.Release, value)), 50, By(ana));
        }

        var signature = FingerprintOf(ana).Signature;

        if (agreeing == 0)
        {
            Assert.Empty(signature);
        }
        else
        {
            Assert.Equal(new SignatureTrait(DnaTraits.Release, DropsAtOnce, agreeing, release.Length), Assert.Single(signature));
        }
    }

    [Fact]
    public void The_signature_is_strongest_first_by_the_traits_weight_and_how_far_from_typical_it_is()
    {
        var ana = Guid.NewGuid();
        // Release: 0.7 × 1.0. Episode length: 1 × 0.9. Peak: 0.4 × 0.5.
        (string, double)[] traits = [(DnaTraits.Peak, 1), (DnaTraits.Release, 1), (DnaTraits.EpisodeLength, 0.1)];
        Made("One", Dna(traits), 50, By(ana));
        Made("Two", Dna(traits), 50, By(ana));

        Assert.Equal(["Short episodes", DropsAtOnce, "Peaks late"], FingerprintOf(ana).Signature.Select(s => s.Label));
    }

    [Fact]
    public void Their_range_is_the_traits_outside_the_signature_with_a_show_at_each_end()
    {
        var ana = Guid.NewGuid();
        Made("One", Dropped((DnaTraits.SeasonSize, 0.1), (DnaTraits.RunLength, 0.1)), 50, By(ana));
        Made("Two", Dropped((DnaTraits.SeasonSize, 0.9), (DnaTraits.RunLength, 0.5)), 50, By(ana));
        Made("Three", Dropped(), 50, By(ana));
        // Weekly, so release has a show at each end too: but three of four make it their signature.
        Made("Four", Dna((DnaTraits.Release, 0)), 50, By(ana));

        var fingerprint = FingerprintOf(ana);

        Assert.Equal([DropsAtOnce], fingerprint.Signature.Select(s => s.Label));
        Assert.Equal(["Short seasons to long seasons"], fingerprint.Range);
    }

    [Fact]
    public void Made_this_way_are_other_makers_shows_close_to_the_fingerprint_that_share_its_signature_closest_then_most_popular_first()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid();
        Made("Ana's first", Dropped(), 50, By(ana));
        Made("Ana's second", Dropped(), 50, By(ana));
        var same = Made("Same way", Dropped(), 10, By(ben));
        Made("Same way, popular", Dropped(), 90, By(ben));
        // 0.8 of the 5.5 apart: 0.8545 alike.
        Made("Close", Dropped((DnaTraits.SeasonSize, 0.9), (DnaTraits.RunLength, 0.9)), 99, By(ben));
        // 0.85 of the 5.5 apart: 0.8455 alike.
        Made("Too far", Dropped((DnaTraits.SeasonSize, 0.95), (DnaTraits.RunLength, 0.9)), 99, By(ben));
        // 0.87 alike, without the signature.
        Made("Weekly", Dna((DnaTraits.Release, 0)), 99, By(ben));
        Made("No maker credited", Dropped(), 99);
        Made("Only a producer credited", Dropped(), 99, By(ben, "Executive Producer"));
        // Under five traits in common can't be compared.
        Made("Barely known", new() { [DnaTraits.Release] = 1, [DnaTraits.Acclaim] = 0.5 }, 99, By(ben));

        var matches = FingerprintOf(ana).MadeThisWay;

        Assert.Equal([("Same way, popular", 1.0), ("Same way", 1.0), ("Close", 0.85)], matches.Select(m => (m.Title, m.Similarity)));
        Assert.All(matches, m => Assert.Equal([DropsAtOnce], m.SharedTraits));
        Assert.Equal((same.ShowId, same.PosterUrl), (matches[1].ShowId, matches[1].PosterUrl));
    }

    [Fact]
    public void A_match_shares_two_signature_traits_when_the_fingerprint_has_two()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid();
        Made("Ana's first", Dropped((DnaTraits.Peak, 1)), 50, By(ana));
        Made("Ana's second", Dropped((DnaTraits.Peak, 1)), 50, By(ana));
        // 0.97 alike, but it only drops at once.
        Made("One trait", Dropped((DnaTraits.Peak, 0.5)), 50, By(ben));
        Made("Both traits", Dropped((DnaTraits.Peak, 0.9)), 50, By(ben));

        var match = Assert.Single(FingerprintOf(ana).MadeThisWay);

        Assert.Equal("Both traits", match.Title);
        Assert.Equal([DropsAtOnce, "Peaks late"], match.SharedTraits);
    }

    [Fact]
    public void A_creator_without_a_signature_has_no_matches_and_no_kindred()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid();
        Made("Ana's first", Dna(), 50, By(ana));
        Made("Ana's second", Dna(), 50, By(ana));
        Made("Ben's first", Dna(), 50, By(ben));
        Made("Ben's second", Dna(), 50, By(ben));

        var fingerprint = FingerprintOf(ana);

        Assert.Empty(fingerprint.Signature);
        Assert.Empty(fingerprint.MadeThisWay);
        Assert.Empty(fingerprint.Kindred);
    }

    [Fact]
    public void Made_this_way_stops_at_eight_shows()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid();
        Made("Ana's first", Dropped(), 50, By(ana));
        Made("Ana's second", Dropped(), 50, By(ana));
        foreach (var popularity in Enumerable.Range(0, CreatorFingerprints.MaxMatches + 2))
        {
            Made($"Match {popularity}", Dropped(), popularity, By(ben));
        }

        var matches = FingerprintOf(ana).MadeThisWay;

        Assert.Equal(8, matches.Count);
        Assert.Equal(("Match 9", "Match 2"), (matches[0].Title, matches[^1].Title));
    }

    [Fact]
    public void Kindred_creators_have_a_close_fingerprint_and_a_signature_trait_in_common_and_never_made_a_show_together()
    {
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid(), cy = Guid.NewGuid(), dee = Guid.NewGuid(), eve = Guid.NewGuid(), fay = Guid.NewGuid();
        var shared = Made("Ana's first", Dropped(), 50, By(ana));
        Made("Ana's second", Dropped(), 50, By(ana));
        Made("Ben's quiet one", Dropped(), 10, By(ben));
        Made("Ben's popular one", Dropped(), 90, By(ben));
        // 0.87 alike, without a signature.
        Made("Cy's first", Dna((DnaTraits.Release, 0)), 50, By(cy));
        Made("Cy's second", Dna((DnaTraits.Release, 0)), 50, By(cy));
        // Made a show with Ana.
        Credit(dee, shared, "Developer");
        Made("Dee's own", Dropped(), 50, By(dee));
        // 0.8455 alike.
        Made("Eve's first", Dropped((DnaTraits.SeasonSize, 0.95), (DnaTraits.RunLength, 0.9)), 50, By(eve));
        Made("Eve's second", Dropped((DnaTraits.SeasonSize, 0.95), (DnaTraits.RunLength, 0.9)), 50, By(eve));
        // 0.8545 alike.
        Made("Fay's first", Dropped((DnaTraits.SeasonSize, 0.9), (DnaTraits.RunLength, 0.9)), 50, By(fay));
        Made("Fay's second", Dropped((DnaTraits.SeasonSize, 0.9), (DnaTraits.RunLength, 0.9)), 50, By(fay));

        var kindred = FingerprintOf(ana).Kindred;

        Assert.Equal([(ben, 1.0), (fay, 0.85)], kindred.Select(k => (k.PersonId, k.Similarity)));
        // Only the traits both have as a signature: Fay's long seasons aren't Ana's.
        Assert.All(kindred, k => Assert.Equal([DropsAtOnce], k.SharedTraits));
        Assert.Equal(["Ben's popular one", "Ben's quiet one"], kindred[0].ShowTitles);
        Assert.Equal(creatives.First(c => c.PersonId == ben).Name, kindred[0].Name);
    }

    [Fact]
    public void Kindred_stops_at_five_creators()
    {
        var ana = Guid.NewGuid();
        Made("Ana's first", Dropped(), 50, By(ana));
        Made("Ana's second", Dropped(), 50, By(ana));
        foreach (var _ in Enumerable.Range(0, CreatorFingerprints.MaxKindred + 2))
        {
            var other = Guid.NewGuid();
            Made("Other's first", Dropped(), 50, By(other));
            Made("Other's second", Dropped(), 50, By(other));
        }

        Assert.Equal(5, FingerprintOf(ana).Kindred.Count);
    }

    [Fact]
    public void A_shows_DNA_is_read_trait_by_trait_and_a_show_without_traits_has_none()
    {
        var show = Show();
        var now = new DateTimeOffset(Computed);
        var document = Document(show, now) with
        {
            Dna = new ShowDna([new DnaTrait(DnaTraits.Release, 1, DropsAtOnce, ""), new DnaTrait(DnaTraits.Acclaim, 0.5, null, "")])
        };

        var traits = CreatorFingerprints.TraitsOf(document)!;

        Assert.Equal([(DnaTraits.Release, 1.0), (DnaTraits.Acclaim, 0.5)], traits.Select(t => (t.Key, t.Value)));
        Assert.Null(CreatorFingerprints.TraitsOf(Document(show, now)));
        Assert.Null(CreatorFingerprints.TraitsOf(Document(show, now) with { Dna = new ShowDna([]) }));
    }
}
