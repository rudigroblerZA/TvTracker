using TvTracker.IntegrationEvents;
using static Analytics.UnitTests.Build;

namespace Analytics.UnitTests;

/// <summary>
/// A show's DNA: each trait scaled between its anchors, said in words, and left out when there is nothing to go by.
/// </summary>
public class DnaInsightTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset First = new(2015, 1, 5, 2, 0, 0, TimeSpan.Zero);

    private static Dictionary<string, DnaTrait> Dna(ShowCopy show, IEnumerable<EpisodeCopy> episodes, Func<ShowInsights, ShowInsights>? before = null)
    {
        var document = Document(show, Now);
        var dna = new DnaInsight().Apply(Context(Now, show, episodes), before?.Invoke(document) ?? document).Dna;
        return dna?.Traits.ToDictionary(t => t.Key) ?? [];
    }

    /// <summary>
    /// Two weekly seasons of ten 45-minute episodes, the second starting 200 days after the first ended.
    /// </summary>
    private static (ShowCopy Show, List<EpisodeCopy> Episodes) Weekly()
    {
        var show = Show(rating: 8.0);
        var one = Season(show, 1, First, Repeat(8.0, 10));
        var two = Season(show, 2, one[^1].AirsAtUtc!.Value.AddDays(200), Repeat(8.0, 10));
        return (show, [.. one, .. two]);
    }

    [Fact]
    public void No_DNA_before_three_aired_episodes()
    {
        var show = Show();

        Assert.Empty(Dna(show, Season(show, 1, First, 8.0, 8.0)));
        // Specials don't count towards the three, and an episode still to air doesn't either.
        Assert.Empty(Dna(show, [.. Season(show, 0, First, Repeat(8.0, 5)), .. Season(show, 1, Now.AddDays(-8), 8.0, 8.0, 8.0)]));
    }

    [Fact]
    public void Each_measure_is_scaled_between_its_anchors_and_said_in_words()
    {
        var (show, episodes) = Weekly();

        var dna = Dna(show, episodes);

        // (45 − 22) / (60 − 22).
        Assert.Equal((0.61, "About 45 min an episode"), (dna[DnaTraits.EpisodeLength].Value, dna[DnaTraits.EpisodeLength].Detail));
        // On a log scale: 10 a season between 6 and 22.
        Assert.Equal((0.39, "About 10 episodes a season"), (dna[DnaTraits.SeasonSize].Value, dna[DnaTraits.SeasonSize].Detail));
        // 15 hours between 6 and 200.
        Assert.Equal((0.26, "15 h in all"), (dna[DnaTraits.RunLength].Value, dna[DnaTraits.RunLength].Detail));
        Assert.Equal((0, "Released weekly"), (dna[DnaTraits.Release].Value, dna[DnaTraits.Release].Detail));
        // 200 days between 120 and 760.
        Assert.Equal((0.28, "About 7 months between seasons"), (dna[DnaTraits.Pace].Value, dna[DnaTraits.Pace].Detail));
        // 2015 between 1995 and 2025.
        Assert.Equal((0.67, "First aired in 2015"), (dna[DnaTraits.Era].Value, dna[DnaTraits.Era].Detail));
        // 8.0 between 6.8 and 8.6.
        Assert.Equal((0.67, "Rated 8.0 on TVmaze"), (dna[DnaTraits.Acclaim].Value, dna[DnaTraits.Acclaim].Detail));
    }

    [Fact]
    public void Traits_come_in_the_catalogs_order_and_carry_its_label()
    {
        var (show, episodes) = Weekly();

        var traits = new DnaInsight().Apply(Context(Now, show, episodes), Document(show, Now)).Dna!.Traits;

        var order = DnaTraits.All.Select(t => t.Key).Where(k => traits.Any(t => t.Key == k)).ToList();
        Assert.Equal(order, traits.Select(t => t.Key).ToList());
        Assert.All(traits, t => Assert.Equal(DnaTraits.LabelFor(t.Key, t.Value), t.Label));
    }

    [Fact]
    public void A_measure_past_its_anchors_stops_at_the_end_of_the_scale()
    {
        // 90-minute episodes, first aired in 1985, rated 9.5: all beyond the high or low anchor.
        var show = Show(rating: 9.5);
        var episodes = Enumerable.Range(1, 4).Select(i => Episode(show, 1, i, new DateTimeOffset(1985, 3, i, 0, 0, 0, TimeSpan.Zero), 8.0, runtime: 90)).ToList();

        var dna = Dna(show, episodes);

        Assert.Equal((1, 0, 1), (dna[DnaTraits.EpisodeLength].Value, dna[DnaTraits.Era].Value, dna[DnaTraits.Acclaim].Value));
        // Four episodes a season is under the low anchor of six.
        Assert.Equal(0, dna[DnaTraits.SeasonSize].Value);
    }

    [Fact]
    public void What_cant_be_measured_is_left_out()
    {
        // One season, no running times, no rating: no pace, no lengths, no acclaim.
        var show = Show(rating: null);
        var episodes = Enumerable.Range(1, 5).Select(i => Episode(show, 1, i, First.AddDays(7 * i), null, runtime: 0)).ToList();

        var dna = Dna(show, episodes);

        Assert.DoesNotContain(DnaTraits.EpisodeLength, dna.Keys);
        Assert.DoesNotContain(DnaTraits.RunLength, dna.Keys);
        Assert.DoesNotContain(DnaTraits.Pace, dna.Keys);
        Assert.DoesNotContain(DnaTraits.Acclaim, dna.Keys);
        Assert.DoesNotContain(DnaTraits.Peak, dna.Keys);
        Assert.DoesNotContain(DnaTraits.Completion, dna.Keys);
        Assert.Contains(DnaTraits.SeasonSize, dna.Keys);
    }

    [Fact]
    public void Seasons_released_on_one_day_count_towards_release()
    {
        var show = Show();
        var weekly = Season(show, 1, First, Repeat(8.0, 8));
        var drop = Enumerable.Range(1, 8).Select(i => Episode(show, 2, i, First.AddYears(1), 8.0)).ToList();

        var release = Dna(show, [.. weekly, .. drop])[DnaTraits.Release];

        Assert.Equal((0.5, "1 of 2 seasons released at once"), (release.Value, release.Detail));
    }

    [Fact]
    public void The_best_season_is_placed_along_the_run_and_the_trend_is_per_season()
    {
        var show = Show();
        List<double> ratings = [7.0, 7.5, 8.0, 9.0];
        var episodes = ratings
            .SelectMany((rating, i) => Season(show, i + 1, First.AddYears(i), Repeat(rating, 8)))
            .ToList();

        var dna = Dna(show, episodes);

        Assert.Equal((1, "Best season: 4 of 4"), (dna[DnaTraits.Peak].Value, dna[DnaTraits.Peak].Detail));
        // 0.65 a season is past the high anchor of 0.25.
        Assert.Equal((1, "+0.65 a season, on average"), (dna[DnaTraits.Trajectory].Value, dna[DnaTraits.Trajectory].Detail));
    }

    [Fact]
    public void Our_viewers_completion_is_a_trait_only_when_viewing_gave_one()
    {
        var (show, episodes) = Weekly();

        Assert.DoesNotContain(DnaTraits.Completion, Dna(show, episodes).Keys);

        var with = Dna(show, episodes, d => d with { Viewing = new Viewing(50, 0.4, [], null) });
        Assert.Equal((0.4, "40% of our viewers finish it"), (with[DnaTraits.Completion].Value, with[DnaTraits.Completion].Detail));
    }
}
