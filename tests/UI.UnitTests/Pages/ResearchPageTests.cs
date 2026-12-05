using System.Net;
using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The research page, a moderator's: a show's sources, the facts chosen from them and the insight, saved together
/// as the show's trusted record.
/// </summary>
public class ResearchPageTests : PageTests
{
    private static readonly Guid Landman = Guid.NewGuid(), Wikipedia = Guid.NewGuid(), Review = Guid.NewGuid();

    private static readonly string Workspace = $"research/api/v1/research/{Landman}";

    private static ResearchWorkspace Research(bool reviewUsed = true, string? draft = "Landman is about oil. [1]") => new(Landman, "Landman", DateTime.UtcNow.AddHours(-1), draft, null, null,
        [new ResearchSourceItem(Wikipedia, 1, "wikipedia", "https://en.wikipedia.org/wiki/Landman", "Landman (TV series)", "An American drama.", true, DateTime.UtcNow),
         new ResearchSourceItem(Review, reviewUsed ? 2 : null, "page", "https://example.org/review", "A review", "It is good.", reviewUsed, DateTime.UtcNow)],
        [new ResearchFact("creator", "Creator", "text", null, null, null, [new ResearchFactOption("Taylor Sheridan", "source", Wikipedia, "Landman (TV series)")]),
         new ResearchFact("network", "Network", "text", "Network", null, "Paramount+", [new ResearchFactOption("Paramount+", "catalog", null, null)])],
        null, [], [], "a-small-model", false);

    private IRenderedComponent<ResearchPage> Open()
    {
        SignIn();
        var cut = Render<ResearchPage>(p => p.Add(page => page.ShowId, Landman));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Someone_who_isnt_a_moderator_is_told_so()
    {
        var cut = Open();

        Assert.Contains("Only moderators can research shows.", cut.Markup);
    }

    [Fact]
    public void A_moderator_sees_the_sources_numbered_the_facts_with_their_values_and_the_draft()
    {
        Service.Get(Workspace, Research(reviewUsed: false));

        var cut = Open();

        Assert.Equal(["[1]", "–"], cut.FindAll(".research-number").Select(n => n.TextContent));
        Assert.Contains("excluded", cut.FindAll("ol.research-sources > li")[1].ClassName);
        var legends = cut.FindAll(".research-fact legend");
        Assert.Equal(["Creator", "Network"], legends.Select(l => l.QuerySelector("span")!.TextContent));
        Assert.Equal([false, true], legends.Select(l => l.TextContent.Contains("overrides TVmaze", StringComparison.Ordinal)));
        Assert.Equal("Landman is about oil. [1]", cut.Find("textarea.research-insight").GetAttribute("value"));
        Assert.Contains("Save version 1", cut.Find(".research-save button").TextContent);
    }

    [Fact]
    public void Leaving_a_source_out_says_so_to_the_service_and_shows_what_it_then_answers()
    {
        Service.Get(Workspace, Research());
        var cut = Open();
        Service.On(HttpMethod.Put, $"{Workspace}/sources/{Review}", _ =>
        {
            Service.Get(Workspace, Research(reviewUsed: false));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.FindAll("ol.research-sources input[type=checkbox]")[1].Change(false);

        cut.WaitForAssertion(() => Assert.Equal(["[1]", "–"], cut.FindAll(".research-number").Select(n => n.TextContent)));
        Assert.Contains("\"included\":false", Assert.Single(Service.Sent(HttpMethod.Put, $"{Workspace}/sources/{Review}")));
    }

    [Fact]
    public void A_page_is_added_by_its_address_and_the_box_is_emptied()
    {
        Service.Get(Workspace, Research());
        Service.On(HttpMethod.Post, $"{Workspace}/sources", _ => Service.Json(Research()));
        var cut = Open();

        cut.Find("#source-url").Input(" https://example.org/interview ");
        cut.Find("form.research-add").Submit();

        cut.WaitForAssertion(() => Assert.Contains("https://example.org/interview", Assert.Single(Service.Sent(HttpMethod.Post, $"{Workspace}/sources"))));
        cut.WaitForAssertion(() => Assert.True(string.IsNullOrEmpty(cut.Find("#source-url").GetAttribute("value"))));
    }

    [Fact]
    public void Saving_sends_the_insight_and_the_facts_chosen_and_says_what_the_catalog_now_uses()
    {
        Service.Get(Workspace, Research());
        Service.On(HttpMethod.Post, $"{Workspace}/save", _ => Service.Json(new ResearchSaveResult(
            new SavedResearch(Landman, 1, "Landman is about oil. [1]", [], [], DateTime.UtcNow, "ann"), [new ResearchCatalogOutcome("network", "Network", "applied")])));
        var cut = Open();

        // The network follows TVmaze until the moderator picks a value for it.
        cut.FindAll(".research-fact")[1].QuerySelectorAll("input[type=radio]")[0].Change(true);
        cut.Find(".research-save button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Saved version 1. The catalog now uses its network.", cut.Find("[role=status]").TextContent));
        var sent = Assert.Single(Service.Sent(HttpMethod.Post, $"{Workspace}/save"));
        Assert.Contains("\"insight\":\"Landman is about oil. [1]\"", sent);
        Assert.Contains($"\"key\":\"creator\",\"value\":\"Taylor Sheridan\",\"sourceId\":\"{Wikipedia}\"", sent);
        Assert.Contains("\"key\":\"network\",\"value\":\"Paramount\\u002B\",\"sourceId\":null", sent);
    }

    [Fact]
    public void A_save_the_service_refuses_is_said_and_nothing_is_lost()
    {
        Service.Get(Workspace, Research());
        Service.Fails(HttpMethod.Post, $"{Workspace}/save");
        var cut = Open();

        cut.Find(".research-save button").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal("Landman is about oil. [1]", cut.Find("textarea.research-insight").GetAttribute("value"));
    }
}
