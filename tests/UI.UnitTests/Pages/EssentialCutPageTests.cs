using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// A show's essential cut: what watching only the episodes worth it saves, at one of three levels held in the
/// address, with where the member is in it, the longest runs to skip, and each season's episodes marked.
/// </summary>
public partial class EssentialCutPageTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid();

    private static readonly string Path = $"analytics/api/v1/shows/{Show}/essential-cut";

    private static CutEpisode Episode(int number, bool keep = true, string why = "", double? rating = 8.1, bool watched = false, string title = "An episode") =>
        new(Guid.NewGuid(), number, title, rating, keep, why, watched);

    private static CutSeason Season(int number, params CutEpisode[] episodes) => Season(number, 0, episodes);

    private static CutSeason Season(int number, int saved, params CutEpisode[] episodes) => new(number, episodes.Length, episodes.Count(e => e.Keep), saved, episodes);

    private static EssentialCut Cut(string level = "lean", IReadOnlyList<CutSeason>? seasons = null, IReadOnlyList<SkipRun>? skips = null, CutProgress? progress = null) =>
        new(Show, "Severance", level, true, null, new CutTotals(60, 2700), new CutTotals(40, 1800), seasons ?? [], skips ?? [], progress);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The show's cut at <paramref name="query"/>, once it is in or has failed.
    /// </summary>
    private IRenderedComponent<EssentialCutPage> Open(string query = "")
    {
        SignIn();
        Address.NavigateTo($"shows/{Show}/essential-cut{query}");
        var cut = Render<EssentialCutPage>(p => p.Add(x => x.Id, Show));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static string Chosen(IRenderedComponent<EssentialCutPage> cut) => cut.Find("[role=radio][aria-checked=true] .strong").TextContent;

    [Fact]
    public void The_totals_set_the_whole_show_beside_the_cut_and_say_what_is_saved()
    {
        Service.Get(Path, Cut());

        var cut = Open();

        Assert.Equal(["Whole show 45 h 60 episodes", "Essential cut 30 h 40 episodes", "You save 15 h 33% of the show"], cut.FindAll(".cut-total").Select(Text));
        var back = cut.Find($"a[href='shows/{Show}']");
        Assert.Contains("Severance", back.TextContent);
        Assert.Contains("A shorter way through Severance", cut.Markup);
        // Nothing skipped in a run and nothing watched: neither has a place on the page.
        Assert.DoesNotContain("Biggest skips", cut.Markup);
        Assert.Empty(cut.FindAll(".panel"));
    }

    [Theory]
    [InlineData("", "lean", "Lean")]
    [InlineData("?level=essentials", "essentials", "Essentials")]
    [InlineData("?level=light", "light", "Light")]
    // A level the address makes up is not asked for.
    [InlineData("?level=brutal", "lean", "Lean")]
    public void The_address_chooses_the_level_and_lean_is_the_one_without(string query, string asked, string chosen)
    {
        Service.On(HttpMethod.Get, Path, a => Service.Json(Cut(a.Url.Query.Split('=')[1])));

        var cut = Open(query);

        Assert.Equal($"level={asked}", Assert.Single(Service.Queries(Path)));
        Assert.Equal(chosen, Chosen(cut));
        Assert.Equal(["Light", "Lean", "Essentials"], cut.FindAll("[role=radio] .strong").Select(l => l.TextContent));
    }

    [Fact]
    public void Choosing_a_level_puts_it_in_the_address_and_reads_that_cut_and_lean_takes_it_out_again()
    {
        Service.On(HttpMethod.Get, Path, a => Service.Json(Cut(a.Url.Query.Split('=')[1])));
        var cut = Open();

        cut.FindAll("[role=radio]").Single(b => b.TextContent.Contains("Essentials", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("Essentials", Chosen(cut)));
        Assert.EndsWith("/essential-cut?level=essentials", Address.Uri, StringComparison.Ordinal);
        Assert.Equal(["level=lean", "level=essentials"], Service.Queries(Path));

        cut.FindAll("[role=radio]").Single(b => b.TextContent.Contains("Lean", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("Lean", Chosen(cut)));
        Assert.EndsWith("/essential-cut", Address.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void A_member_part_way_through_is_told_what_is_next_in_the_cut_and_what_is_left_either_way()
    {
        var next = Guid.NewGuid();
        Service.Get(Path, Cut(progress: new CutProgress(next, 2, 3, new CutTotals(12, 600), new CutTotals(8, 380))));

        var cut = Open();

        var upNext = cut.Find(".panel a");
        Assert.Equal("S02E03", upNext.TextContent);
        Assert.Equal($"episodes/{next}", upNext.GetAttribute("href"));
        Assert.Equal("From where you are: 10 h left, or 6 h in the cut (8 of 12 episodes).", Text(cut.Find(".panel .small:last-child")));
    }

    [Fact]
    public void A_member_with_nothing_left_in_the_cut_is_told_they_are_caught_up()
    {
        Service.Get(Path, Cut(progress: new CutProgress(null, null, null, new CutTotals(2, 90), new CutTotals(0, 0))));

        var cut = Open();

        Assert.Equal("You're caught up: nothing left to watch in the cut.", Text(cut.Find(".panel")));
        Assert.Empty(cut.FindAll(".panel a"));
    }

    [Fact]
    public void The_biggest_skips_are_the_five_longest_runs_those_furthest_below_their_season_first_among_equals()
    {
        Service.Get(Path, Cut(skips:
        [
            new SkipRun(1, 2, 2, 1, 45, 6.9, 8.0),
            new SkipRun(2, 4, 5, 2, 90, 7.5, 8.0),
            new SkipRun(3, 3, 5, 3, 135, 6.1, 7.9),
            new SkipRun(4, 6, 7, 2, 150, 6.0, 8.0),
            new SkipRun(5, 9, 9, 1, 50, null, 8.2),
            new SkipRun(6, 2, 2, 1, 45, 7.4, 8.0)
        ]));

        var cut = Open();

        Assert.Equal(
        [
            "S03E03–E05 3 episodes · 2 h 15 min · rated 6.1 against the season's 7.9",
            "S04E06–E07 2 episodes · 2 h 30 min · rated 6.0 against the season's 8.0",
            "S02E04–E05 2 episodes · 1 h 30 min · rated 7.5 against the season's 8.0",
            "S01E02 1 episode · 45 min · rated 6.9 against the season's 8.0",
            "S06E02 1 episode · 45 min · rated 7.4 against the season's 8.0"
        ], cut.FindAll(".cut-runs li").Select(Text));
    }

    [Fact]
    public void A_skipped_run_nobody_rated_says_so()
    {
        Service.Get(Path, Cut(skips: [new SkipRun(5, 9, 9, 1, 50, null, 8.2)]));

        var cut = Open();

        Assert.Equal("S05E09 1 episode · 50 min · not rated", Text(cut.Find(".cut-runs li")));
    }

    [Fact]
    public void A_season_says_how_many_it_keeps_and_what_that_saves_and_marks_each_episode_to_watch_to_skip_or_watched()
    {
        var skipped = Episode(2, keep: false, why: "below-average", rating: 6.2);
        Service.Get(Path, Cut(seasons:
        [
            Season(1, 95, Episode(1, why: "series-premiere", watched: true), skipped, Episode(3, why: "season-finale")),
            Season(2, Episode(1, why: "season-premiere"))
        ]));

        var cut = Open();

        Assert.Equal(["Season 1 2 of 3 · saves 1 h 35 min", "Season 2 1 of 1"], cut.FindAll(".cut-season summary").Select(Text));
        var episodes = cut.FindAll(".cut-season")[0].QuerySelectorAll("a");
        Assert.Equal(["1", "2", "3"], episodes.Select(e => e.TextContent));
        Assert.Equal([true, false, true], episodes.Select(e => e.ClassList.Contains("keep")));
        Assert.Equal([false, true, false], episodes.Select(e => e.ClassList.Contains("skip")));
        Assert.Equal([true, false, false], episodes.Select(e => e.ClassList.Contains("watched")));
        Assert.Equal($"episodes/{skipped.EpisodeId}", episodes[1].GetAttribute("href"));
    }

    [Fact]
    public void An_episode_says_why_it_is_kept_or_skipped_and_names_itself_only_once_titles_are_asked_for()
    {
        Service.Get(Path, Cut(seasons:
        [
            Season(1,
                Episode(1, why: "series-premiere", rating: 8.4, watched: true, title: "Good News About Hell"),
                Episode(2, keep: false, why: "below-average", rating: 6.2, title: "Half Loop"),
                Episode(3, why: "unrated", rating: null, title: "In Perpetuity"))
        ]));
        var cut = Open();

        Assert.Equal(
        [
            "S01E01 · rated 8.4 · watch: the first episode · watched",
            "S01E02 · rated 6.2 · skip: well below the season's average",
            "S01E03 · not rated · watch: not rated, kept to be safe"
        ], cut.FindAll(".cut-episodes a").Select(e => e.GetAttribute("title")));
        Assert.DoesNotContain("Half Loop", cut.Markup);

        cut.Find("input[type=checkbox]").Change(true);

        Assert.Equal("S01E02 · Half Loop · rated 6.2 · skip: well below the season's average", cut.FindAll(".cut-episodes a")[1].GetAttribute("title"));
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void Seasons_start_open_unless_there_are_more_than_eight(int seasons, bool open)
    {
        Service.Get(Path, Cut(seasons: [.. Enumerable.Range(1, seasons).Select(n => Season(n, Episode(1)))]));

        var cut = Open();

        Assert.All(cut.FindAll(".cut-season"), s => Assert.Equal(open, s.HasAttribute("open")));
        Assert.Equal(seasons, cut.FindAll(".cut-season").Count);
    }

    [Fact]
    public void A_show_that_cant_be_cut_says_why_and_offers_no_levels_or_totals()
    {
        Service.Get(Path, new EssentialCut(Show, "Severance", "lean", false, "Too few of its episodes are rated to cut it.", new CutTotals(0, 0), new CutTotals(0, 0), [], [], null));

        var cut = Open();

        Assert.Equal("Too few of its episodes are rated to cut it.", cut.Find(".notice").TextContent);
        Assert.Empty(cut.FindAll("[role=radio]"));
        Assert.Empty(cut.FindAll(".cut-total"));
        Assert.DoesNotContain("Season by season", cut.Markup);
    }

    [Fact]
    public void A_show_insights_doesnt_know_says_so()
    {
        var cut = Open();

        Assert.Contains("This show has no episodes in Insights yet.", cut.Markup);
        Assert.Empty(cut.FindAll("h1"));
    }

    [Fact]
    public void A_cut_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("This show has no episodes in Insights yet.", cut.Markup);

        Service.Get(Path, Cut());
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".cut-total");
        Assert.Empty(cut.FindAll("[role=alert]"));
    }
}
