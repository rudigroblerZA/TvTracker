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

    /// <summary>
    /// An answer the phone saved earlier, from a page opened while there was a connection.
    /// </summary>
    private void Saved(string client, string url, object answer) =>
        phone.Responses[$"{client}:{url}"] = JsonSerializer.Serialize(answer, ApiClientBase.JsonOptions);

    private static Episode Aired(Guid id, int number) => new(id, Friends, 1, number, $"Episode {number}", null, DateTimeOffset.UnixEpoch, 22, EpisodeLabel.None);

    [Fact]
    public async Task Up_next_moves_on_to_the_episode_after_when_the_season_was_opened_before()
    {
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}/seasons/1", new SeasonDetail(Friends, 1, "Season 1", null, null, [Aired(Pilot, 1), Aired(Second, 2), Aired(Third, 3)]));
        SavedProgress();
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched([Pilot, Second], null, null, null, null), Ct);

        var item = Assert.Single((await tracking.GetUpNextAsync(Ct))!);
        Assert.Equal((Third, 3, true, 1, 2), (item.Episode.EpisodeId, item.Episode.EpisodeNumber, item.HasAired, item.RemainingAired, item.WatchedCount));
    }

    [Fact]
    public async Task Up_next_drops_a_show_whose_last_saved_episode_was_marked()
    {
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}/seasons/1", new SeasonDetail(Friends, 1, "Season 1", null, null, [Aired(Pilot, 1)]));
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}/seasons/2", new SeasonDetail(Friends, 2, "Season 2", null, null, []));
        SavedProgress();
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);

        Assert.Empty((await tracking.GetUpNextAsync(Ct))!);
    }

    [Fact]
    public async Task A_show_followed_offline_is_among_the_followed_first_with_the_title_its_saved_page_has()
    {
        Saved(ApiClients.Identity, "api/v1/profile", new Profile("ann", "Ann", null, null, "Europe/London", "GB", "en"));
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}?region=GB", new ShowDetail(Friends, "Friends", null, "friends.jpg", null, null, ShowStatus.Ended,
            null, [], [], [], "GB", [], null, null, null));
        await SeenThenOfflineAsync(new[] { Following(Frasier, WatchStatus.Watching) }, () => tracking.GetFollowsAsync(ct: Ct));

        await tracking.FollowAsync(Friends, WatchStatus.PlanToWatch, ct: Ct);

        var follows = (await tracking.GetFollowsAsync(ct: Ct))!;
        Assert.Equal([Friends, Frasier], follows.Select(f => f.ShowId));
        Assert.Equal(("Friends", "friends.jpg", WatchStatus.PlanToWatch), (follows[0].Title, follows[0].PosterUrl, follows[0].Status));
    }

    private static readonly Guid Comedies = Guid.NewGuid(), Dramas = Guid.NewGuid();

    [Fact]
    public async Task Lists_renamed_deleted_and_added_to_offline_show_so_among_the_lists()
    {
        await SeenThenOfflineAsync(new[] { new ListSummary(Comedies, "Comedies", null, 2, DateTime.UnixEpoch), new ListSummary(Dramas, "Dramas", null, 0, DateTime.UnixEpoch) },
            () => tracking.GetListsAsync(Ct));

        await tracking.UpdateListAsync(Comedies, "Sitcoms", "The funny ones", ct: Ct);
        await tracking.AddToListAsync(Comedies, Friends, Ct);
        await tracking.DeleteListAsync(Dramas, Ct);

        var list = Assert.Single((await tracking.GetListsAsync(Ct))!);
        Assert.Equal(("Sitcoms", "The funny ones", 3), (list.Name, list.Description, list.ItemCount));
    }

    [Fact]
    public async Task A_lists_page_shows_what_was_put_in_and_taken_out_offline()
    {
        await SeenThenOfflineAsync(new ListDetail(Comedies, "Comedies", null, [new ListItem(Frasier, "Frasier", null, 1, DateTime.UnixEpoch)], DateTime.UnixEpoch),
            () => tracking.GetListAsync(Comedies, Ct));

        await tracking.AddToListAsync(Comedies, Friends, Ct);
        await tracking.AddToListAsync(Comedies, Friends, Ct);
        await tracking.RemoveFromListAsync(Comedies, Frasier, Ct);

        var item = Assert.Single((await tracking.GetListAsync(Comedies, Ct))!.Items);
        Assert.Equal((Friends, 2), (item.ShowId, item.Position));

        await tracking.DeleteListAsync(Comedies, Ct);

        Assert.Null(await tracking.GetListAsync(Comedies, Ct));
    }

    [Fact]
    public async Task Stars_given_offline_show_as_given_the_last_of_them_winning()
    {
        var ratings = new RatingsClient(http, new Tokens(), phone, connection, new ClientInfo());
        await SeenThenOfflineAsync(new MyRating(2, DateTime.UnixEpoch), () => ratings.GetMyShowRatingAsync(Friends, Ct));

        await ratings.RateShowAsync(Friends, 4, Ct);
        await ratings.RateShowAsync(Friends, 5, Ct);
        await ratings.RateShowAsync(Frasier, 1, Ct);

        Assert.Equal(5, (await ratings.GetMyShowRatingAsync(Friends, Ct))!.Stars);
        // Never rated while there was a connection: the stars given offline are all that is known, and enough.
        Assert.Equal(1, (await ratings.GetMyShowRatingAsync(Frasier, Ct))!.Stars);
    }

    private static SeasonDetail Season(int number, params Episode[] episodes) => new(Friends, number, $"Season {number}", null, null, episodes);

    private void SavedSeason(SeasonDetail season) => Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}/seasons/{season.Number}", season);

    [Fact]
    public async Task A_season_marked_whole_offline_ticks_what_of_its_saved_season_had_aired()
    {
        var unaired = Aired(Guid.NewGuid(), 3) with { AirsAtUtc = DateTimeOffset.UtcNow.AddDays(30) };
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2), unaired));
        await SeenThenOfflineAsync(Progress(), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, 1, null, null), Ct);

        Assert.Equal([Pilot, Second], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task A_season_marked_whole_offline_changes_nothing_when_the_season_was_never_opened()
    {
        await SeenThenOfflineAsync(Progress(Pilot), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, 2, null, null), Ct);

        Assert.Equal([Pilot], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task A_season_marked_whole_offline_moves_up_next_to_the_next_seasons_first_episode()
    {
        var opener = Aired(Guid.NewGuid(), 1) with { SeasonNumber = 2 };
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2)));
        SavedSeason(Season(2, opener));
        SavedProgress();
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, 1, null, null), Ct);

        var item = Assert.Single((await tracking.GetUpNextAsync(Ct))!);
        Assert.Equal((opener.Id, 2, 1), (item.Episode.EpisodeId, item.Episode.SeasonNumber, item.Episode.EpisodeNumber));
    }

    [Fact]
    public async Task Everything_up_to_an_episode_marked_offline_ticks_the_seasons_before_and_the_episodes_up_to_it()
    {
        var opener = Aired(Guid.NewGuid(), 1) with { SeasonNumber = 2 };
        var after = Aired(Guid.NewGuid(), 2) with { SeasonNumber = 2 };
        var special = Aired(Guid.NewGuid(), 1) with { SeasonNumber = 0 };
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}?region=US", new ShowDetail(Friends, "Friends", null, null, null, null, ShowStatus.Ended,
            null, [], [new SeasonSummary(0, "Specials", 1, null), new SeasonSummary(1, "Season 1", 2, null), new SeasonSummary(2, "Season 2", 2, null)], [], "US", [], null, null, null));
        SavedSeason(Season(0, special));
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2)));
        SavedSeason(Season(2, opener, after));
        await SeenThenOfflineAsync(Progress(), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, null, opener.Id, null), Ct);

        Assert.Equal([Pilot, Second, opener.Id], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task A_reaction_chosen_offline_shows_as_chosen_and_counted_and_taken_back_as_gone()
    {
        var ratings = new RatingsClient(http, new Tokens(), phone, connection, new ClientInfo());
        await SeenThenOfflineAsync(new Reactions([new ReactionCount("😂", 1), new ReactionCount("🔥", 2)], "😂"), () => ratings.GetReactionsAsync(Pilot, Ct));

        await ratings.ReactAsync(Pilot, "🔥", Ct);

        var reactions = (await ratings.GetReactionsAsync(Pilot, Ct))!;
        Assert.Equal("🔥", reactions.Mine);
        Assert.Equal([new ReactionCount("🔥", 3)], reactions.Counts);

        await ratings.RemoveReactionAsync(Pilot, Ct);

        reactions = (await ratings.GetReactionsAsync(Pilot, Ct))!;
        Assert.Null(reactions.Mine);
        Assert.Equal([new ReactionCount("🔥", 2)], reactions.Counts);
    }

    private static InboxItem Told(Guid id, bool read = false) => new(id, default, "A new episode", "It airs tonight.", null, Friends, null, DateTime.UnixEpoch, read);

    [Fact]
    public async Task A_notification_read_offline_shows_as_read_and_leaves_the_unread_and_their_count()
    {
        var notifications = new NotificationsClient(http, new Tokens(), phone, connection, new ClientInfo());
        var (first, second, old) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var inbox = new InboxPage([Told(first), Told(second), Told(old, read: true)], 2);
        await SeenThenOfflineAsync(inbox, () => notifications.GetInboxAsync(ct: Ct));
        await SeenThenOfflineAsync(inbox with { Items = [Told(first), Told(second)] }, () => notifications.GetInboxAsync(unreadOnly: true, Ct));
        await SeenThenOfflineAsync(inbox with { Items = [Told(first)] }, () => notifications.GetUnreadCountAsync(Ct));

        await notifications.MarkReadAsync(first, Ct);

        var all = (await notifications.GetInboxAsync(ct: Ct))!;
        Assert.Equal([true, false, true], all.Items.Select(i => i.IsRead));
        Assert.Equal(1, all.UnreadCount);
        Assert.Equal([second], (await notifications.GetInboxAsync(unreadOnly: true, Ct))!.Items.Select(i => i.Id));
        Assert.Equal(1, await notifications.GetUnreadCountAsync(Ct));

        await notifications.MarkAllReadAsync(Ct);

        Assert.All((await notifications.GetInboxAsync(ct: Ct))!.Items, i => Assert.True(i.IsRead));
        Assert.Equal(0, await notifications.GetUnreadCountAsync(Ct));
    }

    [Fact]
    public void A_change_queued_for_recommendations_before_they_moved_goes_to_analytics()
    {
        Assert.Equal(ApiClients.Analytics, ApiClients.For("recommendations"));
        Assert.All(ApiClients.All, name => Assert.Equal(name, ApiClients.For(name)));
    }

    [Fact]
    public void Tracking_and_ratings_keep_their_clients_and_are_answered_by_the_catalog()
    {
        // The names stay, since a phone's saved answers and queued changes go by them; the service behind them is Catalog's.
        Assert.Equal(ApiClients.Catalog, ApiClients.ServiceOf(ApiClients.Tracking));
        Assert.Equal(ApiClients.Catalog, ApiClients.ServiceOf(ApiClients.Ratings));
        Assert.Equal(ApiClients.Social, ApiClients.ServiceOf(ApiClients.Notifications));
        Assert.All(ApiClients.All.Except([ApiClients.Tracking, ApiClients.Ratings, ApiClients.Notifications]), name => Assert.Equal(name, ApiClients.ServiceOf(name)));
    }

    [Fact]
    public async Task A_recommendation_dismissed_offline_leaves_the_saved_recommendations()
    {
        var recommendations = new RecommendationsClient(http, new Tokens(), phone, connection, new ClientInfo());
        await SeenThenOfflineAsync(new[] { new RecommendedShow(Friends, "Friends", null, 0.9, "Because"), new RecommendedShow(Frasier, "Frasier", null, 0.8, "Because") },
            () => recommendations.GetForYouAsync(ct: Ct));

        await recommendations.DismissAsync(Friends, Ct);

        Assert.Equal([Frasier], (await recommendations.GetForYouAsync(ct: Ct))!.Select(r => r.ShowId));
    }

    /// <summary>
    /// What Friends' page saved of what is watched, without which Up Next can't say what comes next.
    /// </summary>
    private void SavedProgress(params Guid[] watched) => Saved(ApiClients.Tracking, $"api/v1/progress/{Friends}", Progress(watched));

    [Fact]
    public async Task Up_next_drops_a_show_whose_watched_episodes_were_never_saved_rather_than_guess_what_is_next()
    {
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2), Aired(Third, 3)));
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);

        Assert.Empty((await tracking.GetUpNextAsync(Ct))!);
    }

    [Fact]
    public async Task Up_next_passes_over_what_was_watched_out_of_order_and_what_has_no_air_date()
    {
        var undated = Aired(Guid.NewGuid(), 3) with { AirsAtUtc = null };
        var fourth = Aired(Guid.NewGuid(), 4);
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2), undated, fourth));
        SavedProgress(Second);
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);

        Assert.Equal(fourth.Id, Assert.Single((await tracking.GetUpNextAsync(Ct))!).Episode.EpisodeId);
    }

    [Fact]
    public async Task Up_next_takes_an_aired_episode_before_one_still_to_air_and_says_which_it_is_by_the_time_now()
    {
        var soon = Aired(Guid.NewGuid(), 2) with { AirsAtUtc = DateTimeOffset.UtcNow.AddDays(7) };
        SavedSeason(Season(1, Aired(Pilot, 1), soon, Aired(Third, 3)));
        SavedProgress();
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);
        var item = Assert.Single((await tracking.GetUpNextAsync(Ct))!);
        Assert.Equal((Third, true), (item.Episode.EpisodeId, item.HasAired));

        await tracking.MarkWatchedAsync(new MarkWatched([Third], null, null, null, null), Ct);
        item = Assert.Single((await tracking.GetUpNextAsync(Ct))!);
        Assert.Equal((soon.Id, false), (item.Episode.EpisodeId, item.HasAired));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(WatchStatus.Paused)]
    public async Task A_show_unfollowed_or_no_longer_being_watched_offline_leaves_up_next(WatchStatus? movedTo)
    {
        await SeenThenOfflineAsync(new[] { Next(Friends, Pilot), Next(Frasier, Second) }, () => tracking.GetUpNextAsync(Ct));

        if (movedTo is { } status)
        {
            await tracking.SetStatusAsync(Friends, status, Ct);
        }
        else
        {
            await tracking.UnfollowAsync(Friends, Ct);
        }

        Assert.Equal([Frasier], (await tracking.GetUpNextAsync(Ct))!.Select(i => i.ShowId));
    }

    private void SavedPage(params int[] seasons) => Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}?region=US", new ShowDetail(Friends, "Friends", null, "friends.jpg",
        null, null, ShowStatus.Ended, null, [], [.. seasons.Select(n => new SeasonSummary(n, $"Season {n}", 3, null))], [], "US", [], null, null, null));

    [Fact]
    public async Task A_show_followed_offline_to_watch_joins_up_next_at_its_first_episode_not_watched()
    {
        SavedPage(0, 1);
        SavedSeason(Season(0, Aired(Guid.NewGuid(), 1) with { SeasonNumber = 0 }));
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2), Aired(Third, 3)));
        var recent = Next(Frasier, Guid.NewGuid());
        recent = recent with { Episode = recent.Episode with { AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-1) } };
        var soon = Next(Guid.NewGuid(), Guid.NewGuid());
        soon = soon with { HasAired = false, Episode = soon.Episode with { AirsAtUtc = DateTimeOffset.UtcNow.AddDays(7) } };
        await SeenThenOfflineAsync(new[] { recent, soon }, () => tracking.GetUpNextAsync(Ct));

        await tracking.FollowAsync(Friends, WatchStatus.Watching, ct: Ct);
        await tracking.MarkWatchedAsync(new MarkWatched([Pilot], null, null, null, null), Ct);

        // Something to watch now, most recently aired first, comes before what is still to air.
        var list = (await tracking.GetUpNextAsync(Ct))!;
        Assert.Equal([Frasier, Friends, soon.ShowId], list.Select(i => i.ShowId));
        Assert.Equal(("Friends", "friends.jpg", Second, true, 2, 1, 3),
            (list[1].ShowTitle, list[1].PosterUrl, list[1].Episode.EpisodeId, list[1].HasAired, list[1].RemainingAired, list[1].WatchedCount, list[1].AiredCount));
    }

    [Theory]
    [InlineData(WatchStatus.Watching, false)]
    [InlineData(WatchStatus.PlanToWatch, true)]
    public async Task A_show_followed_offline_stays_off_up_next_when_its_page_was_never_opened_or_it_isnt_being_watched(WatchStatus status, bool page)
    {
        if (page)
        {
            SavedPage(1);
        }
        SavedSeason(Season(1, Aired(Pilot, 1)));
        await SeenThenOfflineAsync(new[] { Next(Frasier, Second) }, () => tracking.GetUpNextAsync(Ct));

        await tracking.FollowAsync(Friends, status, ct: Ct);

        Assert.Equal([Frasier], (await tracking.GetUpNextAsync(Ct))!.Select(i => i.ShowId));
    }

    [Fact]
    public async Task A_show_moved_to_watching_offline_joins_up_next_only_when_what_is_next_is_in_a_season_that_was_opened()
    {
        SavedPage(1, 2);
        SavedSeason(Season(1, Aired(Pilot, 1), Aired(Second, 2)));
        SavedProgress(Pilot);
        await SeenThenOfflineAsync(Array.Empty<UpNextItem>(), () => tracking.GetUpNextAsync(Ct));

        await tracking.SetStatusAsync(Friends, WatchStatus.Watching, Ct);
        Assert.Equal(Second, Assert.Single((await tracking.GetUpNextAsync(Ct))!).Episode.EpisodeId);

        // The first season is finished and the second was never opened: what is next can't be told.
        await tracking.MarkWatchedAsync(new MarkWatched([Second], null, null, null, null), Ct);
        Assert.Empty((await tracking.GetUpNextAsync(Ct))!);
    }

    [Fact]
    public async Task Everything_up_to_a_special_marked_offline_ticks_the_special_alone()
    {
        var special = Aired(Guid.NewGuid(), 1) with { SeasonNumber = 0 };
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}?region=US", new ShowDetail(Friends, "Friends", null, null, null, null, ShowStatus.Ended,
            null, [], [new SeasonSummary(0, "Specials", 1, null), new SeasonSummary(1, "Season 1", 1, null)], [], "US", [], null, null, null));
        SavedSeason(Season(0, special));
        SavedSeason(Season(1, Aired(Pilot, 1)));
        await SeenThenOfflineAsync(Progress(), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, null, special.Id, null), Ct);

        Assert.Equal([special.Id], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task Everything_up_to_an_episode_of_a_season_never_opened_ticks_that_episode_alone()
    {
        await SeenThenOfflineAsync(Progress(), () => tracking.GetProgressAsync(Friends, Ct));

        await tracking.MarkWatchedAsync(new MarkWatched(null, Friends, null, Third, null), Ct);

        Assert.Equal([Third], (await tracking.GetProgressAsync(Friends, Ct))!.WatchedEpisodeIds);
    }

    [Fact]
    public async Task A_show_followed_with_a_connection_after_its_page_said_it_wasnt_reads_as_followed_offline()
    {
        service = asked => asked.Method == HttpMethod.Get ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(Following(Friends, WatchStatus.Watching));
        Assert.Null(await tracking.GetFollowAsync(Friends, Ct));
        await tracking.FollowAsync(Friends, ct: Ct);
        service = null;

        Assert.Equal(WatchStatus.Watching, (await tracking.GetFollowAsync(Friends, Ct))!.Status);
        Assert.Empty(phone.Queue);
    }

    [Fact]
    public async Task A_show_unfollowed_with_a_connection_reads_as_not_followed_offline()
    {
        service = asked => asked.Method == HttpMethod.Get ? Json(Following(Friends, WatchStatus.Watching)) : new HttpResponseMessage(HttpStatusCode.NoContent);
        Assert.NotNull(await tracking.GetFollowAsync(Friends, Ct));
        await tracking.UnfollowAsync(Friends, Ct);
        service = null;

        Assert.Null(await tracking.GetFollowAsync(Friends, Ct));
    }

    [Fact]
    public async Task Stars_and_a_reaction_given_with_a_connection_after_the_page_said_there_were_none_show_offline()
    {
        var ratings = new RatingsClient(http, new Tokens(), phone, connection, new ClientInfo());
        service = asked => new HttpResponseMessage(asked.Method == HttpMethod.Get ? HttpStatusCode.NotFound : HttpStatusCode.NoContent);
        Assert.Null(await ratings.GetMyShowRatingAsync(Friends, Ct));
        Assert.Null(await ratings.GetMyEpisodeRatingAsync(Pilot, Ct));
        Assert.Null(await ratings.GetReactionsAsync(Pilot, Ct));
        await ratings.RateShowAsync(Friends, 4, Ct);
        await ratings.RateEpisodeAsync(Pilot, Friends, 5, Ct);
        await ratings.ReactAsync(Pilot, "🔥", Ct);
        service = null;

        Assert.Equal(4, (await ratings.GetMyShowRatingAsync(Friends, Ct))!.Stars);
        Assert.Equal(5, (await ratings.GetMyEpisodeRatingAsync(Pilot, Ct))!.Stars);
        Assert.Equal("🔥", (await ratings.GetReactionsAsync(Pilot, Ct))!.Mine);
        Assert.Equal([new ReactionCount("🔥", 1)], (await ratings.GetReactionsAsync(Pilot, Ct))!.Counts);
    }

    [Fact]
    public async Task A_show_followed_offline_has_its_title_though_its_page_was_saved_before_the_region_was_known_or_changed()
    {
        var identity = new IdentityClient(http, new Tokens(), phone, connection, new ClientInfo());
        var moved = new Profile("ann", "Ann", null, null, "Africa/Johannesburg", "ZA", "en");
        service = _ => Json(moved);
        await identity.UpdateProfileAsync(new UpdateProfile("Ann", null, "Africa/Johannesburg", "ZA", "en"), Ct);
        ShowDetail Page(Guid id, string title, string region) => new(id, title, null, null, null, null, ShowStatus.Ended, null, [], [], [], region, [], null, null, null);
        Saved(ApiClients.Catalog, $"api/v1/shows/{Friends}?region=ZA", Page(Friends, "Friends", "ZA"));
        Saved(ApiClients.Catalog, $"api/v1/shows/{Frasier}?region=US", Page(Frasier, "Frasier", "US"));
        service = null;

        await tracking.FollowAsync(Friends, ct: Ct);
        await tracking.FollowAsync(Frasier, ct: Ct);

        Assert.Equal("Friends", (await tracking.GetFollowAsync(Friends, Ct))!.Title);
        Assert.Equal("Frasier", (await tracking.GetFollowAsync(Frasier, Ct))!.Title);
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
