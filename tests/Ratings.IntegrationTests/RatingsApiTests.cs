using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Ratings.API.Apis;
using TvTracker.IntegrationEvents;

namespace Ratings.IntegrationTests;

/// <summary>
/// Star ratings over HTTP: a member's own rating of a show or an episode, the summary anyone can read, and the events
/// that tell the other services.
/// </summary>
public sealed class RatingsApiTests(RatingsApp app) : IClassFixture<RatingsApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string userId = $"user-{Guid.NewGuid():N}";
    private readonly Guid show = Guid.NewGuid();
    private readonly Guid episode = Guid.NewGuid();

    private HttpClient Me => app.ClientFor(userId);

    [Theory]
    [InlineData("shows")]
    [InlineData("episodes")]
    public async Task A_visitor_cannot_rate_or_read_a_rating_of_their_own(string what)
    {
        var url = $"/api/v1/{what}/{Guid.NewGuid()}/rating";

        using var read = await app.Visitor.GetAsync(url, Ct);
        using var rated = await app.Visitor.PutAsJsonAsync(url, new RateEpisodeRequest(show, 4), Ct);
        using var removed = await app.Visitor.DeleteAsync(url, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, rated.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, removed.StatusCode);
    }

    [Fact]
    public async Task Rating_a_show_keeps_the_stars_and_tells_the_other_services()
    {
        using var rated = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(4), Ct);

        Assert.Equal(HttpStatusCode.NoContent, rated.StatusCode);
        var mine = await RatingsApp.GetAsync<MyRatingDto>(Me, $"/api/v1/shows/{show}/rating");
        Assert.Equal(4, mine.Stars);
        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, mine.RatedAtUtc, TimeSpan.FromMinutes(1));
        var sent = Assert.Single(app.Bus.Of<ShowRatedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal((show, 4), (sent.ShowId, sent.Stars));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public async Task Stars_outside_one_to_five_are_refused_and_nothing_is_kept(int stars)
    {
        using var ofShow = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(stars), Ct);
        using var ofEpisode = await Me.PutAsJsonAsync($"/api/v1/episodes/{episode}/rating", new RateEpisodeRequest(show, stars), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, ofShow.StatusCode);
        Assert.Contains("Stars must be between 1 and 5.", await ofShow.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, ofEpisode.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.ShowRatings.AnyAsync(r => r.UserId == userId, Ct));
        Assert.False(await db.EpisodeRatings.AnyAsync(r => r.UserId == userId, Ct));
        Assert.DoesNotContain(app.Bus.Of<ShowRatedIntegrationEvent>(), e => e.UserId == userId);
        Assert.DoesNotContain(app.Bus.Of<EpisodeRatedIntegrationEvent>(), e => e.UserId == userId);
    }

    [Fact]
    public async Task Rating_a_show_again_replaces_the_first_rating()
    {
        using var first = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(2), Ct);
        using var second = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(5), Ct);

        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(5, (await RatingsApp.GetAsync<MyRatingDto>(Me, $"/api/v1/shows/{show}/rating")).Stars);
        await using var db = app.Context();
        Assert.Equal(1, await db.ShowRatings.CountAsync(r => r.ShowId == show, Ct));
        Assert.Equal([2, 5], app.Bus.Of<ShowRatedIntegrationEvent>().Where(e => e.UserId == userId).Select(e => e.Stars));
    }

    [Fact]
    public async Task Removing_a_show_rating_tells_the_other_services_and_there_is_none_to_remove_twice()
    {
        using var rated = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(3), Ct);

        using var removed = await Me.DeleteAsync($"/api/v1/shows/{show}/rating", Ct);
        using var again = await Me.DeleteAsync($"/api/v1/shows/{show}/rating", Ct);
        using var read = await Me.GetAsync($"/api/v1/shows/{show}/rating", Ct);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        var sent = Assert.Single(app.Bus.Of<ShowRatingRemovedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal(show, sent.ShowId);
    }

    [Fact]
    public async Task A_rating_is_its_members_alone_to_read_and_remove()
    {
        using var rated = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(5), Ct);
        using var another = app.ClientFor($"user-{Guid.NewGuid():N}");

        using var read = await another.GetAsync($"/api/v1/shows/{show}/rating", Ct);
        using var removed = await another.DeleteAsync($"/api/v1/shows/{show}/rating", Ct);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        Assert.Equal(5, (await RatingsApp.GetAsync<MyRatingDto>(Me, $"/api/v1/shows/{show}/rating")).Stars);
    }

    [Fact]
    public async Task A_shows_summary_is_open_to_visitors_and_follows_each_change()
    {
        var before = await RatingsApp.GetAsync<RatingSummaryDto>(app.Visitor, $"/api/v1/shows/{show}/ratings/summary");
        using var another = app.ClientFor($"user-{Guid.NewGuid():N}");
        using var mine = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(5), Ct);
        using var theirs = await another.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(2), Ct);

        var both = await RatingsApp.GetAsync<RatingSummaryDto>(app.Visitor, $"/api/v1/shows/{show}/ratings/summary");
        using var removed = await another.DeleteAsync($"/api/v1/shows/{show}/rating", Ct);
        var one = await RatingsApp.GetAsync<RatingSummaryDto>(app.Visitor, $"/api/v1/shows/{show}/ratings/summary");

        Assert.Equal((0, 0d), (before.Count, before.Average));
        Assert.Equal(2, both.Count);
        Assert.Equal(3.5, both.Average);
        Assert.Equal([0, 1, 0, 0, 1], both.Distribution);
        Assert.Equal((1, 5d), (one.Count, one.Average));
    }

    [Fact]
    public async Task Rating_an_episode_keeps_the_stars_under_its_show_and_tells_the_other_services()
    {
        using var rated = await Me.PutAsJsonAsync($"/api/v1/episodes/{episode}/rating", new RateEpisodeRequest(show, 5), Ct);

        Assert.Equal(HttpStatusCode.NoContent, rated.StatusCode);
        Assert.Equal(5, (await RatingsApp.GetAsync<MyRatingDto>(Me, $"/api/v1/episodes/{episode}/rating")).Stars);
        var sent = Assert.Single(app.Bus.Of<EpisodeRatedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal((show, episode, 5), (sent.ShowId, sent.EpisodeId, sent.Stars));
        var summary = await RatingsApp.GetAsync<RatingSummaryDto>(app.Visitor, $"/api/v1/episodes/{episode}/ratings/summary");
        Assert.Equal((1, 5d), (summary.Count, summary.Average));
    }

    [Fact]
    public async Task Removing_an_episode_rating_names_the_show_it_was_under()
    {
        using var rated = await Me.PutAsJsonAsync($"/api/v1/episodes/{episode}/rating", new RateEpisodeRequest(show, 1), Ct);
        var summarized = await RatingsApp.GetAsync<RatingSummaryDto>(app.Visitor, $"/api/v1/episodes/{episode}/ratings/summary");

        using var removed = await Me.DeleteAsync($"/api/v1/episodes/{episode}/rating", Ct);
        using var again = await Me.DeleteAsync($"/api/v1/episodes/{episode}/rating", Ct);

        Assert.Equal(1, summarized.Count);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        var sent = Assert.Single(app.Bus.Of<EpisodeRatingRemovedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal((show, episode), (sent.ShowId, sent.EpisodeId));
        Assert.Equal(0, (await RatingsApp.GetAsync<RatingSummaryDto>(app.Visitor, $"/api/v1/episodes/{episode}/ratings/summary")).Count);
    }

    [Fact]
    public async Task The_export_holds_the_members_own_ratings_and_nobody_elses()
    {
        using var mine = await Me.PutAsJsonAsync($"/api/v1/shows/{show}/rating", new RateRequest(4), Ct);
        var theirShow = Guid.NewGuid();
        using var another = app.ClientFor($"user-{Guid.NewGuid():N}");
        using var theirs = await another.PutAsJsonAsync($"/api/v1/shows/{theirShow}/rating", new RateRequest(1), Ct);

        using var refused = await app.Visitor.GetAsync("/api/v1/me/export", Ct);
        var export = await RatingsApp.GetAsync<System.Text.Json.JsonElement>(Me, "/api/v1/me/export");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var rating = Assert.Single(export.GetProperty("showRatings").EnumerateArray());
        Assert.Equal(show, rating.GetProperty("showId").GetGuid());
        Assert.Equal(4, rating.GetProperty("stars").GetInt32());
        Assert.DoesNotContain(theirShow.ToString(), export.GetRawText());
    }
}
