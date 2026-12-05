using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The insights on a show's page: for a member, what the numbers say of its seasons, its episodes, who made it and
/// who else its cast is in; nothing for a visitor, and nothing when the insights can't be read.
/// </summary>
public class ShowInsightsPanelTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Finale = Guid.NewGuid(), Pilot = Guid.NewGuid(), Sheridan = Guid.NewGuid(), Other = Guid.NewGuid();

    private static readonly string Path = $"analytics/api/v1/shows/{Show}/insights";

    private static SeasonStats Season(int number, double rating) => new(number, 10, 10, null, null, 45, new RatingPair(rating, null, 0));

    private static ShowInsights Insights() => new(Show, "Yellowstone", DateTime.UtcNow, new RatingPair(8.4, null, 0),
        [Season(1, 8.0), Season(2, 9.0), Season(3, 7.0)], new SeasonHighlight(2, 9.0, "external"), new SeasonHighlight(3, 7.0, "external"), null,
        [new TopEpisode(Finale, 2, 10, "Sins of the Father", null, new RatingPair(9.6, null, 0)), new TopEpisode(Pilot, 1, 1, "Daybreak", null, new RatingPair(8.8, null, 0))],
        new RunFacts(3, 30, 1350, null, null, new SeasonBreak(1, 2, 400)), null,
        [new SharedCast("Kelly Reilly", "Beth", Other, "True Detective", null, "Jordan", false, null)], null, null, null,
        new EpisodePatterns(null, [], null, new Arc(2, 9.0, 3, false)), null);

    private IRenderedComponent<ShowInsightsPanel> Open(IReadOnlyList<Creative>? creatives = null, IReadOnlySet<Guid>? watched = null)
    {
        var cut = Render<ShowInsightsPanel>(p => p.Add(panel => panel.ShowId, Show).Add(panel => panel.Creatives, creatives).Add(panel => panel.Watched, watched));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    [Fact]
    public void A_visitor_sees_no_insights_and_none_are_asked_for()
    {
        Service.Get(Path, Insights());

        var cut = Render<ShowInsightsPanel>(p => p.Add(panel => panel.ShowId, Show));

        Assert.Empty(cut.FindAll("section.insights"));
        Assert.DoesNotContain($"GET {Path}", Service.Calls);
    }

    [Fact]
    public void Insights_that_cant_be_read_leave_the_panel_out_without_an_error()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.FindAll("section.insights, [role=alert]"));
    }

    [Fact]
    public void The_seasons_are_charted_with_the_best_and_weakest_marked_and_where_it_peaked()
    {
        SignIn();
        Service.Get(Path, Insights());

        var cut = Open();

        cut.WaitForElement(".season-chart");
        Assert.Equal(["", "best", "worst"], cut.FindAll(".season-col").Select(c => c.ClassName!.Replace("season-col", "", StringComparison.Ordinal).Trim()));
        // Scaled across the show's own range: the best fills the chart.
        Assert.Contains("height:100%", cut.FindAll(".season-bar")[1].GetAttribute("style"));
        Assert.Contains("Peaked in season 2", cut.Markup);
        Assert.Contains("from season 3 on, it never got back there.", cut.Markup);
    }

    [Fact]
    public void The_best_episodes_are_named_only_once_watched()
    {
        SignIn();
        FlagsOn.Add(TvTracker.FeatureFlags.SpoilerShield);
        Device.Preferences["spoiler-shield"] = "on";
        Service.Get(Path, Insights());

        var cut = Open(watched: new HashSet<Guid> { Pilot });

        cut.WaitForElement("button.spoiler-hidden");
        Assert.Contains("Daybreak", cut.Markup);
        Assert.DoesNotContain("Sins of the Father", cut.Markup);
    }

    [Fact]
    public void A_prolific_creator_is_featured_with_their_career_and_the_other_creators_are_named()
    {
        SignIn();
        Service.Get(Path, Insights() with { Tags = [new ShowTag("prolific-creator", "Prolific creator", "From Taylor Sheridan"), new ShowTag("slow-burn", "Slow burn", "It takes its time")] });
        Creative[] creatives =
        [
            new(Sheridan, "Taylor Sheridan", null, ["Creator", "Executive Producer"], new Career(11, 9, 11, true, ["Landman", "Tulsa King"]), [new ShowRef(Other, "Landman")]),
            new(Guid.NewGuid(), "John Linson", null, ["Creator"], null, [])
        ];

        var cut = Open(creatives);

        var madeBy = cut.WaitForElement(".made-by").TextContent;
        Assert.Contains("From a prolific creator", madeBy);
        Assert.Contains("11 shows behind the camera (created 9, executive producer on 11)", madeBy);
        Assert.Contains("Known for Landman, Tulsa King", madeBy);
        Assert.Contains("Created by", cut.Markup);
        Assert.Contains("John Linson", cut.Markup);
        // The tag would repeat the block above it.
        Assert.DoesNotContain("Prolific creator", cut.Markup);
        Assert.Contains("Slow burn", cut.Markup);
    }

    [Fact]
    public void Shared_cast_and_a_long_break_between_seasons_are_said()
    {
        SignIn();
        Service.Get(Path, Insights());

        var cut = Open();

        var shared = cut.WaitForElement(".shared-cast").TextContent.ReplaceLineEndings(" ");
        Assert.Contains("Kelly Reilly", shared);
        Assert.Contains("is also in", shared);
        Assert.Contains("True Detective", shared);
        Assert.Contains("(Jordan)", shared);
        Assert.Contains("Longest break: 1.1 years between seasons 1 and 2.", cut.Markup);
    }
}
