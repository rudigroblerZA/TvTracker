using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's episode-title formula on its page: the words most of its titles open with, the first few that follow
/// it and the ones that break it, each title behind the spoiler shield until watched. It is an extra: nothing
/// shows for a show without a formula, or when it can't be read.
/// </summary>
public class TitleFormulaSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Pilot = Guid.NewGuid(), Last = Guid.NewGuid();

    private static readonly string Path = $"catalog/api/v1/shows/{Show}/title-formula";

    private static readonly string ProgressPath = $"tracking/api/v1/progress/{Show}";

    private static readonly FormulaTitle[] Examples = [new(Guid.NewGuid(), 1, 2, "The One with the Sonogram at the End"), new(Guid.NewGuid(), 1, 3, "The One with the Thumb")];

    private static readonly FormulaTitle[] Breaks =
    [
        new(Pilot, 1, 1, "Pilot"), new(Last, 10, 17, "The Last One"), new(Guid.NewGuid(), 2, 4, "Another"), new(Guid.NewGuid(), 3, 1, "And Another")
    ];

    private static TitleFormula Formula(string kind = "phrase", string prefix = "The One", int matching = 230, int titled = 236, int exceptions = 0) =>
        new(Show, kind, prefix, matching, titled, Examples, Breaks[..exceptions]);

    private IRenderedComponent<TitleFormulaSection> Open()
    {
        var cut = Render<TitleFormulaSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private IRenderedComponent<TitleFormulaSection> Open(TitleFormula formula)
    {
        Service.Get(Path, formula);
        var cut = Open();
        cut.WaitForElement("h2");
        return cut;
    }

    private void ShieldOn()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        Device.Preferences["spoiler-shield"] = "on";
    }

    [Fact]
    public void A_show_without_a_formula_has_no_section()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void A_formula_that_cant_be_read_leaves_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Theory]
    [InlineData("numbered", "Chapter", 24, 24, "Numbered episodes: all 24 titles open with “Chapter” and a number.")]
    [InlineData("numbered", "Chapter", 22, 24, "Numbered episodes: 22 of 24 titles open with “Chapter” and a number.")]
    [InlineData("article", "The", 236, 236, "Every title starts “The” (all 236).")]
    [InlineData("article", "The", 230, 236, "Nearly every title starts “The” (230 of 236).")]
    [InlineData("phrase", "The One", 230, 236, "A title formula: 230 of 236 episode titles open with “The One”.")]
    [InlineData("phrase", "The One", 236, 236, "A title formula: all 236 episode titles open with “The One”.")]
    public void The_formula_is_put_in_a_sentence_for_its_kind_with_how_many_titles_follow_it(string kind, string prefix, int matching, int titled, string lead)
    {
        var cut = Open(Formula(kind, prefix, matching, titled));

        Assert.Equal("Episode titles", cut.Find("h2").TextContent);
        Assert.Equal(lead, Text(cut.Find("h2 + p")));
    }

    [Fact]
    public void The_first_titles_that_follow_it_are_listed_and_with_none_that_break_it_nothing_more_is_said()
    {
        var cut = Open(Formula(matching: 236));

        Assert.Equal(["S01E02 The One with the Sonogram at the End", "S01E03 The One with the Thumb"], Texts(cut, ".formula-examples li"));
        Assert.Empty(cut.FindAll("section > p.small"));
    }

    [Theory]
    [InlineData(235, 1, "The one that breaks it: S01E01 Pilot")]
    [InlineData(234, 2, "The 2 that break it: S01E01 Pilot, S10E17 The Last One")]
    [InlineData(226, 2, "10 break it, among them: S01E01 Pilot, S10E17 The Last One")]
    public void The_titles_that_break_it_are_named_and_counted_when_there_are_more_than_shown(int matching, int shown, string breaks)
    {
        var cut = Open(Formula(matching: matching, exceptions: shown));

        Assert.Equal(breaks, Text(cut.Find("section > p.small")));
    }

    [Fact]
    public void Under_the_spoiler_shield_a_visitor_sees_no_title_and_isnt_asked_about()
    {
        ShieldOn();

        var cut = Open(Formula(exceptions: 2));

        cut.WaitForAssertion(() => Assert.Equal(["S01E02 Title hidden", "S01E03 Title hidden"], Texts(cut, ".formula-examples li")));
        Assert.Equal("6 break it, among them: S01E01 Title hidden, S10E17 Title hidden", Text(cut.Find("section > p.small")));
        Assert.DoesNotContain($"GET {ProgressPath}", Service.Calls);
    }

    [Fact]
    public async Task Under_the_spoiler_shield_a_member_sees_the_titles_of_what_they_have_watched()
    {
        ShieldOn();
        SignIn();
        // The show page has the session loaded before its sections ask who is watching.
        await Services.GetRequiredService<UserSession>().EnsureLoadedAsync();
        Service.Get(ProgressPath, new ShowProgress(Show, WatchStatus.Watching, 236, 236, 2, 1, null, [], [Pilot, Examples[0].EpisodeId]));

        var cut = Open(Formula(exceptions: 2));

        cut.WaitForAssertion(() => Assert.Equal(["S01E02 The One with the Sonogram at the End", "S01E03 Title hidden"], Texts(cut, ".formula-examples li")));
        Assert.Equal("6 break it, among them: S01E01 Pilot, S10E17 Title hidden", Text(cut.Find("section > p.small")));

        // A hidden title is shown when asked for.
        cut.Find(".formula-examples button.spoiler-hidden").Click();

        Assert.Equal("S01E03 The One with the Thumb", Text(cut.FindAll(".formula-examples li")[1]));
    }

    [Fact]
    public async Task A_member_who_hasnt_started_the_show_has_every_title_hidden()
    {
        ShieldOn();
        SignIn();
        await Services.GetRequiredService<UserSession>().EnsureLoadedAsync();

        var cut = Open(Formula());

        cut.WaitForAssertion(() => Assert.Contains($"GET {ProgressPath}", Service.Calls));
        cut.WaitForAssertion(() => Assert.Equal(["S01E02 Title hidden", "S01E03 Title hidden"], Texts(cut, ".formula-examples li")));
    }

    [Fact]
    public async Task When_what_the_member_has_watched_cant_be_read_the_section_is_left_out()
    {
        SignIn();
        await Services.GetRequiredService<UserSession>().EnsureLoadedAsync();
        Service.Get(Path, Formula());
        Service.Fails(HttpMethod.Get, ProgressPath);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains($"GET {ProgressPath}", Service.Calls));
        Assert.Empty(cut.Markup.Trim());
    }
}
