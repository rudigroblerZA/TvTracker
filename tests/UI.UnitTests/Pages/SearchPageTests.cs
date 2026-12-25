using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The search page as it opens on a shared link: the search and what there is to filter by are read side by side.
/// </summary>
public class SearchPageTests : PageTests
{
    private const string Shows = "catalog/api/v1/shows";
    private const string Genres = "catalog/api/v1/genres";
    private static readonly string[] Drama = ["Drama"];

    private IRenderedComponent<Search> Open()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("search?q=harbor");
        return Render<Search>();
    }

    [Fact]
    public async Task The_shows_do_not_wait_for_the_genres_which_are_offered_once_they_are_in()
    {
        Service.Get(Shows, new PagedResult<ShowSummary>([new(Guid.NewGuid(), "Harbor", null, 2024, ShowStatus.Ended, null, [])], 1, 24, 1));
        Service.Get(Genres, Drama);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Services.AddSingleton<IHttpClientFactory>(new Holding(Service.Http, "api/v1/genres", release.Task));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("1 result", Texts(cut, "p.muted")));
        Assert.Equal(["All genres"], Texts(cut, "select[aria-label=Genre] option"));

        release.SetResult();
        await cut.WaitForAssertionAsync(() => Assert.Equal(["All genres", "Drama"], Texts(cut, "select[aria-label=Genre] option")));
    }

    [Fact]
    public void With_the_catalog_out_of_reach_it_says_so_and_can_be_asked_again()
    {
        Service.Unreachable = true;
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection, or try again in a moment."], Alerts(cut)));

        Service.Unreachable = false;
        Service.Get(Shows, new PagedResult<ShowSummary>([], 1, 24, 0));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("No shows found for “harbor”.", Text(cut.Find("p.empty-state")), StringComparison.Ordinal));
        Assert.Empty(Alerts(cut));
    }
}
