using TvTracker.IntegrationEvents;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class TrackingClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<List<Follow>?> GetFollowsAsync(WatchStatus? status = null, CancellationToken ct = default) =>
        GetAsync<List<Follow>>(ApiClients.Tracking, status is null ? "api/v1/follows" : $"api/v1/follows?status={status}", ct, cacheForOffline: true,
            withPending: (saved, waiting) => PendingTracking.FollowsAsync(saved, waiting, status));

    public Task<Follow?> GetFollowAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<Follow>(ApiClients.Tracking, $"api/v1/follows/{showId}", ct, cacheForOffline: true,
            withPending: (saved, waiting) => PendingTracking.FollowAsync(saved, waiting, showId));

    /// <param name="from">Where the follow started (<see cref="FollowSources"/>), when the show was opened from a tool's results.</param>
    public Task<Follow?> FollowAsync(Guid showId, WatchStatus status = WatchStatus.Watching, string? from = null, CancellationToken ct = default) =>
        SendAsync<Follow>(ApiClients.Tracking, HttpMethod.Post,
            from is null ? $"api/v1/follows/{showId}" : $"api/v1/follows/{showId}?{FollowSources.Parameter}={Uri.EscapeDataString(from)}", new { status }, ct, queueIfOffline: true,
            onSent: follow => FollowIsNowAsync(showId, follow));

    public Task UnfollowAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Delete, $"api/v1/follows/{showId}", null, ct, queueIfOffline: true,
            onSent: () => ResaveAsync<Follow>(ApiClients.Tracking, $"api/v1/follows/{showId}", _ => null));

    public Task<Follow?> SetStatusAsync(Guid showId, WatchStatus status, CancellationToken ct = default) =>
        SendAsync<Follow>(ApiClients.Tracking, HttpMethod.Put, $"api/v1/follows/{showId}/status", new { status }, ct, queueIfOffline: true,
            onSent: follow => FollowIsNowAsync(showId, follow));

    /// <summary>
    /// Keeps the follow the service answered a change with as the saved answer for the show's follow: the show page
    /// doesn't ask again after following, and offline would otherwise show the answer from before.
    /// </summary>
    private Task FollowIsNowAsync(Guid showId, Follow? follow) =>
        follow is null ? Task.CompletedTask : ResaveAsync<Follow>(ApiClients.Tracking, $"api/v1/follows/{showId}", _ => follow);

    /// <summary>
    /// Bring your history: up to 500 watches with their own times; null with the flag off.
    /// </summary>
    public Task<ImportWatchesResult?> ImportWatchesAsync(IReadOnlyList<ImportedWatch> watches, CancellationToken ct = default) =>
        SendAsync<ImportWatchesResult>(ApiClients.Tracking, HttpMethod.Post, "api/v1/watched/import", new { watches }, ct);

    /// <summary>
    /// Marks episodes watched. The current time is sent so offline replays keep it.
    /// </summary>
    public Task MarkWatchedAsync(MarkWatched request, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Post, "api/v1/watched",
            request with { WatchedAtUtc = request.WatchedAtUtc ?? DateTimeOffset.UtcNow }, ct, queueIfOffline: true);

    public Task UnmarkWatchedAsync(Guid episodeId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Delete,
            $"api/v1/watched/{episodeId}?changedAt={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}", null, ct, queueIfOffline: true);

    /// <summary>
    /// Shows being watched or on the watchlist, with their next unwatched aired episodes, for Tonight's plan.
    /// </summary>
    public Task<List<TonightShow>?> GetTonightQueueAsync(int perShow = 6, CancellationToken ct = default) =>
        GetAsync<List<TonightShow>>(ApiClients.Tracking, $"api/v1/tonight/queue?perShow={perShow}", ct);

    public Task<List<UpNextItem>?> GetUpNextAsync(CancellationToken ct = default) =>
        GetAsync<List<UpNextItem>>(ApiClients.Tracking, "api/v1/up-next", ct, cacheForOffline: true, withPending: PendingTracking.UpNextAsync);

    public Task<List<CalendarItem>?> GetCalendarAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        GetAsync<List<CalendarItem>>(ApiClients.Tracking,
            $"api/v1/calendar?from={Uri.EscapeDataString(fromUtc.ToString("O"))}&to={Uri.EscapeDataString(toUtc.ToString("O"))}",
            ct, cacheForOffline: true);

    public Task<ShowProgress?> GetProgressAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowProgress>(ApiClients.Tracking, $"api/v1/progress/{showId}", ct, cacheForOffline: true, withPending: PendingTracking.ProgressAsync);

    public Task<Stats?> GetStatsAsync(CancellationToken ct = default) =>
        GetAsync<Stats>(ApiClients.Tracking, "api/v1/stats", ct, cacheForOffline: true);

    public Task<List<ListSummary>?> GetListsAsync(CancellationToken ct = default) =>
        GetAsync<List<ListSummary>>(ApiClients.Tracking, "api/v1/lists", ct, cacheForOffline: true, withPending: PendingTracking.ListsAsync);

    public Task<ListDetail?> GetListAsync(Guid id, CancellationToken ct = default) =>
        GetAsync<ListDetail>(ApiClients.Tracking, $"api/v1/lists/{id}", ct, cacheForOffline: true,
            withPending: (saved, waiting) => PendingTracking.ListAsync(saved, waiting, id));

    /// <summary>
    /// The caller's plan limits for lists, and how many they have.
    /// </summary>
    public Task<ListLimits?> GetListLimitsAsync(CancellationToken ct = default) =>
        GetAsync<ListLimits>(ApiClients.Tracking, "api/v1/lists/limits", ct);

    public Task<ListSummary?> CreateListAsync(string name, string? description, CancellationToken ct = default) =>
        SendAsync<ListSummary>(ApiClients.Tracking, HttpMethod.Post, "api/v1/lists", new { name, description }, ct);

    /// <param name="shared">Share it on Social; null leaves it as it is.</param>
    public Task UpdateListAsync(Guid id, string name, string? description, bool? shared = null, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Put, $"api/v1/lists/{id}", new { name, description, shared }, ct, queueIfOffline: true);

    /// <summary>
    /// Gives a list a link anyone can open, or returns the one it has.
    /// </summary>
    public Task<ListLink?> CreateListLinkAsync(Guid id, CancellationToken ct = default) =>
        SendAsync<ListLink>(ApiClients.Tracking, HttpMethod.Post, $"api/v1/lists/{id}/link", null, ct);

    public Task DeleteListLinkAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Delete, $"api/v1/lists/{id}/link", null, ct);

    /// <summary>
    /// The list a link opens; null when the link was turned off or never existed. Needs no sign-in.
    /// </summary>
    public Task<LinkedList?> GetLinkedListAsync(string token, CancellationToken ct = default) =>
        GetAsync<LinkedList>(ApiClients.Tracking, $"api/v1/linked-lists/{Uri.EscapeDataString(token)}", ct);

    public Task DeleteListAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Delete, $"api/v1/lists/{id}", null, ct, queueIfOffline: true);

    public Task AddToListAsync(Guid listId, Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Post, $"api/v1/lists/{listId}/items", new { showId }, ct, queueIfOffline: true);

    public Task RemoveFromListAsync(Guid listId, Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Tracking, HttpMethod.Delete, $"api/v1/lists/{listId}/items/{showId}", null, ct, queueIfOffline: true);
}
