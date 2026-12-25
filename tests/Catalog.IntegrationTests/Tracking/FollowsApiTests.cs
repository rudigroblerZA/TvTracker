using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using static Catalog.IntegrationTests.TrackedShows;

namespace Catalog.IntegrationTests;

/// <summary>
/// Follows, watched episodes and what is read from them (up next, the calendar, progress, stats, tonight's queue and
/// the export), asked over HTTP (<see cref="TrackingApp"/>). Each test is a member of its own.
/// </summary>
public sealed class FollowsApiTests(TrackingApp app) : IClassFixture<TrackingApp>, IAsyncLifetime
{
    private readonly string userId = $"member-{Guid.NewGuid():N}";
    private HttpClient member = null!;

    public async ValueTask InitializeAsync()
    {
        await SeedAsync(app);
        member = app.ClientFor(userId);
    }

    public ValueTask DisposeAsync()
    {
        member.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Tracking_is_for_members()
    {
        foreach (var url in new[]
        {
            "/api/v1/follows", $"/api/v1/follows/{Harbour}", "/api/v1/up-next", $"/api/v1/progress/{Harbour}", "/api/v1/stats", "/api/v1/tonight/queue",
            "/api/v1/me/export", "/api/v1/lists",
        })
        {
            using var response = await app.Visitor.GetAsync(url, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{url} answered {(int)response.StatusCode}");
        }
        using var follow = await app.Visitor.PostAsync($"/api/v1/follows/{Harbour}", null, Ct);
        using var watch = await app.Visitor.PostAsJsonAsync("/api/v1/watched", new { showId = Harbour }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, follow.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, watch.StatusCode);
    }

    [Fact]
    public async Task A_member_whose_deletion_is_recorded_is_turned_away_and_nobody_else()
    {
        using var stays = app.ClientFor($"stays-{Guid.NewGuid():N}");
        await using (var db = app.Context())
        {
            await db.MarkErasedAsync(userId, Ct);
        }

        using var follow = await member.PostAsync($"/api/v1/follows/{Harbour}", null, Ct);
        using var others = await stays.PostAsync($"/api/v1/follows/{Harbour}", null, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, follow.StatusCode);
        Assert.True(others.IsSuccessStatusCode);
        await using var after = app.Context();
        Assert.False(await after.Follows.AnyAsync(f => f.UserId == userId, Ct));
    }

    [Fact]
    public async Task Following_a_show_starts_it_as_watching_and_tells_the_other_services_once()
    {
        using var first = await member.PostAsync($"/api/v1/follows/{Harbour}", null, Ct);
        var follow = await first.Content.ReadFromJsonAsync<FollowDto>(Ct);
        using var again = await member.PostAsync($"/api/v1/follows/{Harbour}", null, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(("Harbour Lights", ShowStatus.Airing, WatchStatus.Watching, 0, 4, TrackingApp.Now.UtcDateTime),
            (follow!.Title, follow.ShowStatus!.Value, follow.Status, follow.WatchedCount, follow.AiredCount, follow.FollowedAtUtc));
        Assert.Equal(Harbour, Assert.Single(Mine<ShowFollowedIntegrationEvent>()).ShowId);
    }

    [Fact]
    public async Task Following_with_a_status_keeps_it_and_following_again_changes_it()
    {
        await FollowAsync(Bakery, WatchStatus.PlanToWatch);
        var planned = await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Bakery}");

        await FollowAsync(Bakery, WatchStatus.Paused);
        var paused = await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Bakery}");

        Assert.Equal((WatchStatus.PlanToWatch, WatchStatus.Paused), (planned.Status, paused.Status));
    }

    [Fact]
    public async Task Follows_are_listed_by_title_and_can_be_narrowed_to_a_status()
    {
        await FollowAsync(Bakery, WatchStatus.PlanToWatch);
        await FollowAsync(Harbour);

        var all = await TrackingApp.GetAsync<List<FollowDto>>(member, "/api/v1/follows");
        var planned = await TrackingApp.GetAsync<List<FollowDto>>(member, "/api/v1/follows?status=PlanToWatch");

        Assert.Equal(["Harbour Lights", "Night Bakery"], all.Select(f => f.Title));
        Assert.Equal([Bakery], planned.Select(f => f.ShowId));
    }

    [Fact]
    public async Task A_follow_is_its_members_alone()
    {
        await FollowAsync(Harbour);
        using var other = app.ClientFor($"other-{Guid.NewGuid():N}");

        using var read = await other.GetAsync($"/api/v1/follows/{Harbour}", Ct);
        using var status = await other.PutAsJsonAsync($"/api/v1/follows/{Harbour}/status", new { status = WatchStatus.Stopped }, Ct);
        using var unfollow = await other.DeleteAsync($"/api/v1/follows/{Harbour}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unfollow.StatusCode);
        Assert.Empty(await TrackingApp.GetAsync<List<FollowDto>>(other, "/api/v1/follows"));
        Assert.Equal(WatchStatus.Watching, (await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Harbour}")).Status);
    }

    [Fact]
    public async Task Unfollowing_removes_the_follow_and_tells_the_other_services()
    {
        await FollowAsync(Harbour);

        using var unfollow = await member.DeleteAsync($"/api/v1/follows/{Harbour}", Ct);
        using var again = await member.DeleteAsync($"/api/v1/follows/{Harbour}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, unfollow.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(Harbour, Assert.Single(Mine<ShowUnfollowedIntegrationEvent>()).ShowId);
    }

    [Fact]
    public async Task Setting_a_follow_to_completed_says_so_once()
    {
        await FollowAsync(Harbour);

        using var completed = await member.PutAsJsonAsync($"/api/v1/follows/{Harbour}/status", new { status = WatchStatus.Completed }, Ct);
        using var again = await member.PutAsJsonAsync($"/api/v1/follows/{Harbour}/status", new { status = WatchStatus.Completed }, Ct);

        Assert.Equal(WatchStatus.Completed, (await completed.Content.ReadFromJsonAsync<FollowDto>(Ct))!.Status);
        Assert.Single(Mine<ShowCompletedIntegrationEvent>());
    }

    [Fact]
    public async Task Marking_episodes_watched_follows_their_show_and_says_which_were_new()
    {
        var first = await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0], HarbourEpisodes[1] } });
        var second = await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[1], HarbourEpisodes[2] } });

        Assert.Equal(2, first.Added);
        Assert.Equal([HarbourEpisodes[2]], second.EpisodeIds);
        var follow = await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Harbour}");
        Assert.Equal((WatchStatus.Watching, 3, 4), (follow.Status, follow.WatchedCount, follow.AiredCount));
        Assert.Single(Mine<ShowFollowedIntegrationEvent>());
        Assert.Equal([2, 1], Mine<EpisodeWatchedIntegrationEvent>().Select(e => e.EpisodeIds.Count));
    }

    [Fact]
    public async Task Marking_a_season_watched_takes_only_what_has_aired()
    {
        var season2 = await WatchAsync(new { showId = Harbour, seasonNumber = 2 });

        Assert.Equal([HarbourEpisodes[3]], season2.EpisodeIds);
    }

    [Fact]
    public async Task Marking_a_whole_show_watched_leaves_out_specials_and_what_hasnt_aired()
    {
        var all = await WatchAsync(new { showId = Harbour });

        Assert.Equal(HarbourEpisodes[..4].Order(), all.EpisodeIds.Order());
    }

    [Fact]
    public async Task Marking_up_to_an_episode_takes_those_before_it_and_the_episode_itself_even_unaired()
    {
        var upToSecond = await WatchAsync(new { showId = Harbour, upToEpisodeId = HarbourEpisodes[1] });
        var upToUnaired = await WatchAsync(new { showId = Harbour, upToEpisodeId = Unaired });

        Assert.Equal(HarbourEpisodes[..2].Order(), upToSecond.EpisodeIds.Order());
        Assert.Equal(HarbourEpisodes[2..].Order(), upToUnaired.EpisodeIds.Order());
    }

    [Fact]
    public async Task Marking_up_to_an_episode_of_another_show_or_naming_nothing_is_refused()
    {
        using var wrongShow = await member.PostAsJsonAsync("/api/v1/watched", new { showId = Harbour, upToEpisodeId = BakeryEpisodes[0] }, Ct);
        using var nothing = await member.PostAsJsonAsync("/api/v1/watched", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, wrongShow.StatusCode);
        Assert.Contains("isn't part of this show", await wrongShow.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode);
        Assert.Empty(Mine<EpisodeWatchedIntegrationEvent>());
    }

    [Fact]
    public async Task Watching_everything_aired_of_an_ended_show_completes_it_but_not_of_one_still_airing()
    {
        await WatchAsync(new { showId = Bakery });
        await WatchAsync(new { showId = Harbour });

        Assert.Equal(WatchStatus.Completed, (await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Bakery}")).Status);
        Assert.Equal(WatchStatus.Watching, (await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Harbour}")).Status);
        Assert.Equal(Bakery, Assert.Single(Mine<ShowCompletedIntegrationEvent>()).ShowId);
    }

    [Fact]
    public async Task A_watch_given_a_time_keeps_it_unless_it_is_in_the_future()
    {
        var lastWeek = TrackingApp.Now.AddDays(-7);
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0] }, watchedAtUtc = lastWeek });
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[1] }, watchedAtUtc = TrackingApp.Now.AddDays(2) });

        Assert.Equal([lastWeek, TrackingApp.Now], Mine<EpisodeWatchedIntegrationEvent>().Select(e => e.WatchedAtUtc!.Value));
    }

    [Fact]
    public async Task Unmarking_an_episode_removes_the_watch_and_tells_the_other_services()
    {
        await WatchAsync(new { showId = Bakery });

        using var unmark = await member.DeleteAsync($"/api/v1/watched/{BakeryEpisodes[1]}", Ct);
        using var again = await member.DeleteAsync($"/api/v1/watched/{BakeryEpisodes[1]}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, unmark.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(BakeryEpisodes[1], Assert.Single(Mine<EpisodeUnwatchedIntegrationEvent>()).EpisodeId);
        // The show was completed by the watch; taking one back puts it in progress again.
        var follow = await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Bakery}");
        Assert.Equal((WatchStatus.Watching, 1), (follow.Status, follow.WatchedCount));
    }

    [Fact]
    public async Task An_unmark_made_before_the_episode_was_watched_again_is_left_out()
    {
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0] } });
        var before = Uri.EscapeDataString(TrackingApp.Now.AddHours(-1).ToString("O"));

        using var stale = await member.DeleteAsync($"/api/v1/watched/{HarbourEpisodes[0]}?changedAt={before}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal(1, (await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Harbour}")).WatchedCount);
    }

    [Fact]
    public async Task Imported_history_keeps_each_watchs_own_time_and_a_second_import_adds_nothing()
    {
        var (first, second) = (TrackingApp.Now.AddYears(-2), TrackingApp.Now.AddYears(-1));
        var history = new
        {
            watches = new[]
            {
                new { episodeId = HarbourEpisodes[0], watchedAtUtc = first },
                new { episodeId = HarbourEpisodes[1], watchedAtUtc = second },
                new { episodeId = Guid.NewGuid(), watchedAtUtc = second },
            }
        };

        using var import = await member.PostAsJsonAsync("/api/v1/watched/import", history, Ct);
        using var again = await member.PostAsJsonAsync("/api/v1/watched/import", history, Ct);

        Assert.Equal(2, (await import.Content.ReadFromJsonAsync<ImportWatchesResult>(Ct))!.Added);
        Assert.Equal(0, (await again.Content.ReadFromJsonAsync<ImportWatchesResult>(Ct))!.Added);
        Assert.Equal([first, second], Mine<EpisodeWatchedIntegrationEvent>().Select(e => e.WatchedAtUtc!.Value).Order());
        // Followed from the earliest watch, not from the day of the import.
        Assert.Equal(first.UtcDateTime, (await TrackingApp.GetAsync<FollowDto>(member, $"/api/v1/follows/{Harbour}")).FollowedAtUtc);
    }

    [Fact]
    public async Task An_import_of_no_watches_or_more_than_500_is_refused()
    {
        var tooMany = Enumerable.Range(0, ImportWatchesRequest.MaxWatches + 1).Select(_ => new { episodeId = Guid.NewGuid(), watchedAtUtc = TrackingApp.Now });

        using var none = await member.PostAsJsonAsync("/api/v1/watched/import", new { watches = Array.Empty<object>() }, Ct);
        using var many = await member.PostAsJsonAsync("/api/v1/watched/import", new { watches = tooMany }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
    }

    [Fact]
    public async Task Up_next_is_the_first_aired_episode_not_yet_watched_with_how_many_are_left()
    {
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0] } });

        var upNext = Assert.Single(await TrackingApp.GetAsync<List<UpNextItemDto>>(member, "/api/v1/up-next"));

        Assert.Equal(("Harbour Lights", "The Ferry", true, 3, 1, 4), (upNext.ShowTitle, upNext.Episode.Title, upNext.HasAired, upNext.RemainingAired, upNext.WatchedCount, upNext.AiredCount));
    }

    [Fact]
    public async Task Up_next_for_a_show_all_caught_up_is_its_next_episode_to_air_and_follows_a_new_watch_at_once()
    {
        await WatchAsync(new { showId = Harbour, seasonNumber = 1 });
        var behind = Assert.Single(await TrackingApp.GetAsync<List<UpNextItemDto>>(member, "/api/v1/up-next"));

        await WatchAsync(new { showId = Harbour, seasonNumber = 2 });
        var caughtUp = Assert.Single(await TrackingApp.GetAsync<List<UpNextItemDto>>(member, "/api/v1/up-next"));

        Assert.Equal(("Back to Port", true), (behind.Episode.Title, behind.HasAired));
        Assert.Equal(("Fog", false, 0), (caughtUp.Episode.Title, caughtUp.HasAired, caughtUp.RemainingAired));
    }

    [Fact]
    public async Task The_calendar_lists_followed_shows_episodes_in_the_range_with_what_was_watched()
    {
        await WatchAsync(new { showId = Harbour, seasonNumber = 2 });
        await FollowAsync(Bakery);
        var range = $"from={Stamp(TrackingApp.Now.AddDays(-7))}&to={Stamp(TrackingApp.Now.AddDays(7))}";

        var calendar = await TrackingApp.GetAsync<List<CalendarItemDto>>(member, $"/api/v1/calendar?{range}");

        Assert.Equal([("Harbour Lights", "Back to Port", true), ("Harbour Lights", "Fog", false)], calendar.Select(i => (i.ShowTitle, i.Episode.Title, i.Watched)));
    }

    [Fact]
    public async Task The_calendar_leaves_out_stopped_shows_and_refuses_a_range_over_62_days()
    {
        await FollowAsync(Harbour, WatchStatus.Stopped);

        var calendar = await TrackingApp.GetAsync<List<CalendarItemDto>>(member,
            $"/api/v1/calendar?from={Stamp(TrackingApp.Now.AddDays(-7))}&to={Stamp(TrackingApp.Now.AddDays(7))}");
        using var tooLong = await member.GetAsync($"/api/v1/calendar?from={Stamp(TrackingApp.Now)}&to={Stamp(TrackingApp.Now.AddDays(63))}", Ct);
        using var backwards = await member.GetAsync($"/api/v1/calendar?from={Stamp(TrackingApp.Now)}&to={Stamp(TrackingApp.Now.AddDays(-1))}", Ct);

        Assert.Empty(calendar);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
    }

    [Fact]
    public async Task Progress_counts_aired_episodes_watched_by_season_and_names_the_next()
    {
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0], HarbourEpisodes[1], HarbourSpecial } });

        var progress = await TrackingApp.GetAsync<ShowProgressDto>(member, $"/api/v1/progress/{Harbour}");

        // The special is watched but isn't part of the count; the percentage is of aired episodes.
        Assert.Equal((WatchStatus.Watching, 5, 4, 2, 50.0), (progress.Status!.Value, progress.EpisodeCount, progress.AiredCount, progress.WatchedCount, progress.PercentComplete));
        Assert.Equal("Storm Warning", progress.NextEpisode!.Title);
        Assert.Equal([new SeasonProgressDto(0, 1, 1, 1), new SeasonProgressDto(1, 3, 3, 2), new SeasonProgressDto(2, 2, 1, 0)], progress.Seasons);
        Assert.Equal(3, progress.WatchedEpisodeIds.Count);
    }

    [Fact]
    public async Task Progress_on_a_show_not_followed_is_empty_rather_than_missing()
    {
        var progress = await TrackingApp.GetAsync<ShowProgressDto>(member, $"/api/v1/progress/{Bakery}");

        Assert.Null(progress.Status);
        Assert.Equal((2, 0, 0.0, "First Batch"), (progress.AiredCount, progress.WatchedCount, progress.PercentComplete, progress.NextEpisode!.Title));
    }

    [Fact]
    public async Task Stats_add_up_episodes_minutes_genres_and_years()
    {
        await WatchAsync(new { showId = Bakery, watchedAtUtc = TrackingApp.Now.AddYears(-1) });
        await WatchAsync(new { showId = Harbour, seasonNumber = 1 });

        var stats = await TrackingApp.GetAsync<StatsDto>(member, "/api/v1/stats");

        Assert.Equal((5, 200, 2, 1), (stats.EpisodesWatched, stats.MinutesWatched, stats.ShowsFollowed, stats.ShowsCompleted));
        Assert.Equal(new GenreCountDto("Comedy", 2), stats.TopGenres.Single(g => g.Genre == "Comedy"));
        Assert.Equal(3, stats.TopGenres.Single(g => g.Genre == "Drama").Episodes);
        Assert.Equal([new YearStatsDto(2026, 3, 140, 1), new YearStatsDto(2025, 2, 60, 1)], stats.Years);
    }

    [Fact]
    public async Task Tonights_queue_is_the_aired_episodes_left_of_shows_being_watched_or_planned()
    {
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0] } });
        await FollowAsync(Bakery, WatchStatus.Paused);

        var queue = Assert.Single(await TrackingApp.GetAsync<List<TonightShowDto>>(member, "/api/v1/tonight/queue?perShow=2"));

        Assert.Equal(("Harbour Lights", 1, TrackingApp.Now.UtcDateTime), (queue.Title, queue.WatchedCount, queue.LastWatchedAtUtc!.Value));
        Assert.Equal(["The Ferry", "Storm Warning"], queue.Episodes.Select(e => e.Title));
    }

    [Fact]
    public async Task An_episode_with_no_length_is_given_the_shows_usual_one_and_marked_as_a_guess()
    {
        await WatchAsync(new { showId = Harbour, seasonNumber = 1 });

        var queue = Assert.Single(await TrackingApp.GetAsync<List<TonightShowDto>>(member, "/api/v1/tonight/queue"));

        Assert.Equal(new TonightEpisodeDto(HarbourEpisodes[3], 2, 1, "Back to Port", 45, true), Assert.Single(queue.Episodes));
    }

    [Fact]
    public async Task The_export_holds_the_members_follows_watches_and_lists_and_no_one_elses()
    {
        await WatchAsync(new { episodeIds = new[] { HarbourEpisodes[0] } });
        using var other = app.ClientFor($"other-{Guid.NewGuid():N}");
        using var followed = await other.PostAsync($"/api/v1/follows/{Bakery}", null, Ct);

        var export = await member.GetStringAsync("/api/v1/me/export", Ct);

        Assert.Contains(Harbour.ToString(), export, StringComparison.Ordinal);
        Assert.Contains(HarbourEpisodes[0].ToString(), export, StringComparison.Ordinal);
        Assert.DoesNotContain(Bakery.ToString(), export, StringComparison.Ordinal);
    }

    private IEnumerable<T> Mine<T>() where T : TvTracker.EventBus.IntegrationEvent, TvTracker.EventBus.IAboutMember => app.Bus.Of<T>().Where(e => e.UserId == userId);

    private async Task FollowAsync(Guid showId, WatchStatus? status = null)
    {
        using var response = await member.PostAsJsonAsync($"/api/v1/follows/{showId}", new { status }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<MarkWatchedResult> WatchAsync(object request)
    {
        using var response = await member.PostAsJsonAsync("/api/v1/watched", request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MarkWatchedResult>(Ct))!;
    }

    private static string Stamp(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("O"));
}
