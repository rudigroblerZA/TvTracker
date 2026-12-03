using System.Net;
using System.Text.Json;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// Changes made on the phone without a connection: the saved answers show them as done while they wait
/// (<see cref="PendingTracking"/>), and once there is a connection they are sent in order and the banner's counts
/// kept (<see cref="OfflineChanges"/>).
/// </summary>
public class OfflineChangesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Friends = Guid.NewGuid(), Frasier = Guid.NewGuid();
    private static readonly Guid Pilot = Guid.NewGuid(), Second = Guid.NewGuid(), Third = Guid.NewGuid();

    private readonly PhoneStorage phone = new();
    private readonly ConnectionState connection = new();
    private readonly StandInHttp http;
    private readonly TrackingClient tracking;
    private readonly OfflineChanges changes;

    /// <summary>
    /// What the service answers while there is a connection; null for none.
    /// </summary>
    private Func<StandInHttp.Asked, HttpResponseMessage>? service;

    public OfflineChangesTests()
    {
        http = new StandInHttp(asked => service?.Invoke(asked) ?? throw new HttpRequestException("No route to host."));
        tracking = new TrackingClient(http, new Tokens(), phone, connection, new ClientInfo());
        changes = new OfflineChanges(phone, tracking, connection);
    }

    private static HttpResponseMessage Json(object answer) => StandInHttp.Json(JsonSerializer.Serialize(answer, ApiClientBase.JsonOptions));

    private static UpNextItem Next(Guid show, Guid episode) =>
        new(show, "A show", null, new EpisodeRef(episode, show, 1, 1, "An episode", null, 22), true, 3, 0, 3);

    private static ShowProgress Progress(params Guid[] watched) => new(Friends, WatchStatus.Watching, 3, 3, watched.Length, 0, null, [], watched);

    private static Follow Following(Guid show, WatchStatus status) => new(show, "A show", null, null, status, 0, 3, DateTime.UnixEpoch);

    /// <summary>
    /// Reads once with a connection, so the answer is saved, then loses the connection.
    /// </summary>
    private async Task SeenThenOfflineAsync<T>(object answer, Func<Task<T>> read)
    {
        service = _ => Json(answer);
        await read();
        service = null;
    }

    [Fact]
    public async Task An_episode_marked_watched_offline_leaves_the_saved_up_next()
    {
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot), Next(Frasier, Second) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);

        Assert.Equal([Frasier], (await tracking.GetUpNextAsync(Ct))!.Select(i => i.ShowId));
        Assert.Equal(1, connection.Pending);
    }

    [Fact]
    public async Task Saved_progress_shows_what_was_marked_and_unmarked_offline_the_last_change_to_an_episode_winning()
    {
        await SeenThenOfflineAsync(Progress(Pilot), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.UnmarkWatchedAsync(Pilot, Ct);
        await tracking.MarkWatchedAsync(new MarkWatched([Second, Third], null, null, null, null), Ct);
        await tracking.UnmarkWatchedAsync(Third, Ct);
        await tracking.MarkWatchedAsync(new MarkWatched([Third], null, null, null, null), Ct);
        await tracking.UnmarkWatchedAsync(Second, Ct);

        Assert.Equal([Third], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task A_season_marked_at_once_names_no_episodes_so_the_saved_answers_stay_as_they_were()
    {
        await SeenThenOfflineAsync(Progress(Pilot), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, 1, null, null), Ct);

        Assert.Equal([Pilot], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task A_show_unfollowed_offline_is_gone_from_the_saved_shows_and_a_status_changed_shows_changed()
    {
        await SeenThenOfflineAsync(new[] { Following(Friends, WatchStatus.Watching), Following(Frasier, WatchStatus.Watching) }, () => tracking.GetFollowsAsync(ct: Ct));

        await tracking.UnfollowAsync(Friends, Ct);
        await tracking.SetStatusAsync(Frasier, WatchStatus.Paused, Ct);

        var follow = Assert.Single((await tracking.GetFollowsAsync(ct: Ct))!);
        Assert.Equal((Frasier, WatchStatus.Paused), (follow.ShowId, follow.Status));
    }

    [Fact]
    public async Task A_show_followed_offline_reads_as_followed_though_it_was_never_seen_so()
    {
        Assert.Null(await tracking.FollowAsync(Friends, WatchStatus.PlanToWatch, ct: Ct));

        Assert.Equal(WatchStatus.PlanToWatch, (await tracking.GetFollowAsync(Friends, Ct))!.Status);

        await tracking.UnfollowAsync(Friends, Ct);
        // Nothing saved and nothing queued leaves it followed: as before, there is no answer to give.
        await Assert.ThrowsAsync<HttpRequestException>(() => tracking.GetFollowAsync(Friends, Ct));
    }

    [Fact]
    public async Task With_a_connection_the_changes_are_sent_oldest_first_and_none_are_left_waiting()
    {
        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);
        await tracking.UnfollowAsync(Frasier, Ct);
        var before = http.Requests.Count;
        service = _ => new HttpResponseMessage(HttpStatusCode.NoContent);

        Assert.Equal(0, await changes.SendAsync(Ct));

        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], http.Requests.Skip(before).Select(r => r.Method));
        Assert.Empty(phone.Queue);
        Assert.Equal((false, 0, 0), (connection.IsOffline, connection.Pending, connection.Refused));
    }

    [Fact]
    public async Task A_change_the_service_wont_take_leaves_the_queue_and_is_counted_for_the_person_to_see()
    {
        await tracking.SetStatusAsync(Friends, WatchStatus.Paused, Ct);
        await tracking.UnfollowAsync(Frasier, Ct);
        service = asked => new HttpResponseMessage(asked.Method == HttpMethod.Put ? HttpStatusCode.Conflict : HttpStatusCode.NoContent);

        Assert.Equal(0, await changes.SendAsync(Ct));

        Assert.Empty(phone.Queue);
        Assert.Equal(1, connection.Refused);
        connection.DismissRefused();
        Assert.Equal(0, connection.Refused);
    }

    [Fact]
    public async Task A_service_in_trouble_keeps_its_change_and_those_after_it_in_order()
    {
        await tracking.UnfollowAsync(Friends, Ct);
        await tracking.SetStatusAsync(Frasier, WatchStatus.Paused, Ct);
        await tracking.UnfollowAsync(Frasier, Ct);
        var before = http.Requests.Count;
        service = asked => new HttpResponseMessage(asked.Method == HttpMethod.Put ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);

        Assert.Equal(2, await changes.SendAsync(Ct));

        Assert.Equal(2, http.Requests.Count - before);
        Assert.Equal(["PUT", "DELETE"], phone.Queue.Select(c => c.Method));
        Assert.Equal((2, 0), (connection.Pending, connection.Refused));
    }

    [Fact]
    public async Task Still_without_a_connection_everything_waits_and_the_app_says_it_is_offline()
    {
        await tracking.UnfollowAsync(Friends, Ct);
        connection.ReportOnline();

        Assert.Equal(1, await changes.SendAsync(Ct));

        Assert.Single(phone.Queue);
        Assert.True(connection.IsOffline);
    }

    [Fact]
    public async Task A_session_that_has_ended_keeps_the_queue_for_after_the_next_sign_in()
    {
        await tracking.UnfollowAsync(Friends, Ct);
        service = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<SignInRequiredException>(() => changes.SendAsync(Ct));

        Assert.Single(phone.Queue);
    }

    [Fact]
    public async Task What_waited_from_last_time_is_counted_before_there_is_a_connection_to_send_it_on()
    {
        await phone.EnqueueAsync(new PendingRequest(ApiClients.Tracking, "DELETE", $"api/v1/follows/{Friends}", null, DateTimeOffset.UnixEpoch));

        Assert.Equal(1, await changes.CountAsync());
        Assert.Equal(1, connection.Pending);
    }
}
