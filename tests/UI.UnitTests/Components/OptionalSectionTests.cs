using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A section a page works without (here the episode grid on a show's page): shown when its service answers, and
/// left out without a word, and without taking the page down, when the service fails or the session has ended.
/// </summary>
public class OptionalSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid();

    private static readonly string GridPath = $"catalog/api/v1/shows/{Show}/episode-grid";

    private static readonly string ProgressPath = $"tracking/api/v1/progress/{Show}";

    private static EpisodeGrid Grid()
    {
        var cells = Enumerable.Range(1, 6).Select(n => new GridCell(Guid.NewGuid(), 1, n, $"Episode {n}", 7 + n * 0.3, true)).ToList();
        return new EpisodeGrid(Show, [new GridSeason(1, 8.1, cells)], cells[^1], cells[0], new GridRun(cells[1], cells[5], 8.2));
    }

    private IRenderedComponent<EpisodeGridSection> Open()
    {
        var cut = Render<EpisodeGridSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {GridPath}", Service.Calls));
        return cut;
    }

    [Fact]
    public void The_section_shows_when_its_service_answers()
    {
        Service.Get(GridPath, Grid());

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("Episode grid", cut.Find("h2").TextContent));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void The_section_is_left_out_when_its_service_fails(HttpStatusCode status)
    {
        Service.Fails(HttpMethod.Get, GridPath, status);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public async Task The_section_is_left_out_when_a_later_call_for_it_finds_the_session_ended()
    {
        SignIn();
        // The show page has the session loaded before its sections ask who is watching.
        await Services.GetRequiredService<UserSession>().EnsureLoadedAsync();
        Service.Get(GridPath, Grid());
        Service.Fails(HttpMethod.Get, ProgressPath, HttpStatusCode.Unauthorized);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains($"GET {ProgressPath}", Service.Calls));
        Assert.Empty(cut.Markup.Trim());
    }
}
