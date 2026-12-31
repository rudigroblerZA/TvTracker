using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// What was being written when a sign-in ended by itself is there again after signing in (<see cref="Drafts"/>).
/// On the web that is a page loaded afresh, on the same browser tab: here, new services over the same device.
/// </summary>
public class DraftsTests : PageTests
{
    private static readonly Guid Episode = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    private static readonly Guid Show = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Mine = Guid.Parse("c0000000-0000-0000-0000-000000000001");

    private sealed class Tab : DraftsTests;

    private async Task<Tab> SignedInAgainAsync(string userId = "ann")
    {
        var tab = new Tab();
        await tab.InitializeAsync();
        tab.Services.AddSingleton<IPlatformServices>(Device);
        tab.SignIn(userId);
        tab.Answer();
        return tab;
    }

    private void Answer()
    {
        Service.Get($"ratings/api/v1/episodes/{Episode}/comments", new CommentsPage(false, 1,
            [new Comment(Mine, "Ann", "First thoughts", false, true, DateTime.UtcNow.AddMinutes(-5))]));
        Service.Get($"ratings/api/v1/shows/{Show}/community-insights", new CommunityInsights(0, []));
    }

    private async Task StartAsync()
    {
        SignIn();
        Answer();
        await Services.GetRequiredService<UserSession>().EnsureLoadedAsync();
    }

    private IRenderedComponent<EpisodeComments> Comments()
    {
        var cut = Render<EpisodeComments>(p => p.Add(x => x.EpisodeId, Episode).Add(x => x.ShowId, Show).Add(x => x.Watched, true));
        cut.WaitForElement("ul.comments");
        return cut;
    }

    private static string? Written(IRenderedComponent<EpisodeComments> cut) => cut.Find("textarea[aria-label=Comment]").GetAttribute("value");

    [Fact]
    public async Task A_comment_half_written_is_back_in_its_box_after_signing_in_and_only_once()
    {
        await StartAsync();
        var cut = Comments();
        cut.Find("textarea[aria-label=Comment]").Input("That ending! I never saw");
        cut.Find("form input[type=checkbox]").Change(true);
        Assert.Empty(Device.Drafts);

        Connection.ReportSessionEnded();

        Assert.Single(Device.Drafts);
        await using var tab = await SignedInAgainAsync();
        var again = tab.Comments();
        again.WaitForAssertion(() => Assert.Equal("That ending! I never saw", Written(again)));
        Assert.True(again.Find("form input[type=checkbox]").HasAttribute("checked"));
        Assert.Empty(Device.Drafts);

        await using var later = await SignedInAgainAsync();
        Assert.Null(Written(later.Comments()));
    }

    [Fact]
    public async Task A_comment_being_edited_is_open_again_with_its_new_words()
    {
        await StartAsync();
        var cut = Comments();
        cut.FindAll("button").Single(b => Text(b) == "Edit").Click();
        cut.Find("textarea[aria-label='Edit your comment']").Input("Second thoughts");

        Connection.ReportSessionEnded();

        await using var tab = await SignedInAgainAsync();
        var again = tab.Comments();
        again.WaitForAssertion(() => Assert.Equal("Second thoughts", again.Find("textarea[aria-label='Edit your comment']").GetAttribute("value")));
    }

    [Fact]
    public async Task Somebody_else_signing_in_doesnt_get_it()
    {
        await StartAsync();
        Comments().Find("textarea[aria-label=Comment]").Input("Mine alone");
        Connection.ReportSessionEnded();

        await using var tab = await SignedInAgainAsync("bea");

        Assert.Null(Written(tab.Comments()));
        Assert.Empty(Device.Drafts);
    }

    [Fact]
    public async Task Nothing_written_keeps_nothing()
    {
        await StartAsync();
        Comments();

        Connection.ReportSessionEnded();

        Assert.Empty(Device.Drafts);
    }

    [Fact]
    public async Task A_tip_and_a_correction_come_back_with_their_forms_open()
    {
        await StartAsync();
        var tip = Render<CommunityInsightsSection>(p => p.Add(s => s.ShowId, Show));
        tip.Find("button.btn-quiet").Click();
        tip.Find("textarea").Input("Skip the pilot");
        var correction = Render<SuggestCorrection>(p => p.Add(s => s.ShowId, Show));
        correction.Find("button").Click();
        correction.Find("textarea").Input("A better summary");
        correction.Find("input[type=text]").Input("the network's page");

        Connection.ReportSessionEnded();

        await using var tab = await SignedInAgainAsync();
        var tipAgain = tab.Render<CommunityInsightsSection>(p => p.Add(s => s.ShowId, Show));
        tipAgain.WaitForAssertion(() => Assert.Equal("Skip the pilot", tipAgain.Find("textarea").GetAttribute("value")));
        var correctionAgain = tab.Render<SuggestCorrection>(p => p.Add(s => s.ShowId, Show));
        correctionAgain.WaitForAssertion(() => Assert.Equal("A better summary", correctionAgain.Find("textarea").GetAttribute("value")));
        Assert.Equal("the network's page", correctionAgain.Find("input[type=text]").GetAttribute("value"));
    }

    [Fact]
    public async Task On_the_phone_the_page_stays_and_so_does_its_form_which_isnt_filled_in_again_later()
    {
        await StartAsync();
        var drafts = Services.GetRequiredService<Drafts>();
        using (drafts.Keep("list:1", () => new ListDraft("Winter", null)))
        {
            Connection.ReportSessionEnded();
            Connection.ClearSessionEnded();
        }
        Device.Drafts.Clear();

        Assert.Null(await drafts.TakeAsync<ListDraft>("list:1"));
    }

    [Fact]
    public async Task On_the_phone_a_form_that_went_with_its_page_is_filled_in_when_it_is_back()
    {
        await StartAsync();
        var drafts = Services.GetRequiredService<Drafts>();
        var form = drafts.Keep("list:1", () => new ListDraft("Winter", null));
        Connection.ReportSessionEnded();
        // The phone keeps none with the device: what the app holds is enough.
        Device.Drafts.Clear();
        form.Dispose();
        Connection.ClearSessionEnded();

        Assert.Equal(new ListDraft("Winter", null), await drafts.TakeAsync<ListDraft>("list:1"));
    }
}
