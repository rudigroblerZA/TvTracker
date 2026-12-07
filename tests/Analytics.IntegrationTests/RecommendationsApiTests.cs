using System.Net;
using Analytics.API.Apis;
using Analytics.Data;
using Microsoft.EntityFrameworkCore;

namespace Analytics.IntegrationTests;

/// <summary>
/// Recommendations over HTTP: a show's "shows like this" is open to visitors, as its page is; a member's picks and
/// the shows they dismissed are their own.
/// </summary>
public sealed class RecommendationsApiTests(AnalyticsWorld world) : IClassFixture<AnalyticsWorld>
{
    private readonly AnalyticsApp app = world.App;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ShowCopy Show(string title, string genre, double popularity = 0) =>
        new() { ShowId = Guid.NewGuid(), Title = title, PosterUrl = $"https://posters.example/{title}.jpg", Genres = [genre], Popularity = popularity };

    private async Task SaveAsync(params object[] rows)
    {
        await using var db = app.Context();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task A_visitor_sees_the_shows_like_a_show_with_their_titles_and_posters()
    {
        // A genre no other show in the world has.
        var genre = $"Genre {Guid.NewGuid():N}";
        var (show, alike) = (Show("Lighthouse", genre), Show("Breakwater", genre));
        await SaveAsync(show, alike);

        var similar = await AnalyticsApp.GetAsync<List<RecommendedShowDto>>(app.Visitor, $"/api/v1/shows/{show.ShowId}/similar");

        var one = Assert.Single(similar);
        Assert.Equal((alike.ShowId, "Breakwater", alike.PosterUrl, $"Also {genre.ToLowerInvariant()}"), (one.ShowId, one.Title, one.PosterUrl, one.Reason));

        // DNA twins are a paid insight: a member on Plus gets them (none here, with no DNA), a visitor doesn't.
        var plus = AnalyticsWorld.NewMember();
        await app.PutOnPlusAsync(plus);
        Assert.Empty(await AnalyticsApp.GetAsync<List<DnaTwinDto>>(app.ClientFor(plus), $"/api/v1/shows/{show.ShowId}/dna-twins"));
        Assert.Equal(HttpStatusCode.NotFound, await AnalyticsApp.StatusAsync(app.Visitor, $"/api/v1/shows/{show.ShowId}/dna-twins"));
    }

    [Fact]
    public async Task Picks_and_dismissals_are_for_members()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await AnalyticsApp.StatusAsync(app.Visitor, "/api/v1/for-you"));
        using var dismissed = await app.Visitor.PostAsync($"/api/v1/dismissals/{Guid.NewGuid()}", null, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, dismissed.StatusCode);
    }

    [Fact]
    public async Task A_dismissed_show_leaves_the_members_picks_at_once_and_their_list_is_due_again()
    {
        var member = AnalyticsWorld.NewMember();
        var client = app.ClientFor(member);
        // Nothing is known of the member, so they get what is popular: this, before anything else in the world.
        var hit = Show("Everyone's watching", "Drama", popularity: 100_000);
        await SaveAsync(hit);
        Assert.Equal(hit.ShowId, (await AnalyticsApp.GetAsync<List<RecommendedShowDto>>(client, "/api/v1/for-you?limit=1")).Single().ShowId);

        using var dismissed = await client.PostAsync($"/api/v1/dismissals/{hit.ShowId}", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, dismissed.StatusCode);
        Assert.DoesNotContain(hit.ShowId, (await AnalyticsApp.GetAsync<List<RecommendedShowDto>>(client, "/api/v1/for-you?limit=30")).Select(p => p.ShowId));
        await using (var db = app.Context())
        {
            Assert.True(await db.RecommendationsDue.AnyAsync(d => d.UserId == member, Ct));
            Assert.Equal(hit.ShowId, (await db.Dismissals.SingleAsync(d => d.UserId == member, Ct)).ShowId);
        }
        // And it is in what they can take with them.
        var export = await AnalyticsApp.GetAsync<AnalyticsExportDto>(client, "/api/v1/me/export");
        Assert.Equal(hit.ShowId, Assert.Single(export.DismissedShows).ShowId);
        Assert.NotEmpty(export.Recommendations);

        using var undone = await client.DeleteAsync($"/api/v1/dismissals/{hit.ShowId}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, undone.StatusCode);
        await using var read = app.Context();
        Assert.False(await read.Dismissals.AnyAsync(d => d.UserId == member, Ct));
    }
}
