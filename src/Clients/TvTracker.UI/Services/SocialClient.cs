using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class SocialClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<MySocial?> GetMeAsync(CancellationToken ct = default) =>
        GetAsync<MySocial>(ApiClients.Social, "api/v1/me/social", ct);

    public Task<SocialSettings?> UpdateSettingsAsync(SocialSettings settings, CancellationToken ct = default) =>
        SendAsync<SocialSettings>(ApiClients.Social, HttpMethod.Put, "api/v1/me/social/settings", settings, ct);

    /// <summary>
    /// The newest activity of the people the user follows; pass the last page's NextBefore for older items.
    /// </summary>
    public Task<Feed?> GetFeedAsync(DateTime? before = null, CancellationToken ct = default) =>
        GetAsync<Feed>(ApiClients.Social, before is { } b ? $"api/v1/feed?before={Uri.EscapeDataString(b.ToString("O"))}" : "api/v1/feed", ct);

    public Task<List<SocialPerson>?> SearchAsync(string query, CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, $"api/v1/people?q={Uri.EscapeDataString(query)}", ct);

    public Task<SocialPersonPage?> GetPersonAsync(string userId, CancellationToken ct = default) =>
        GetAsync<SocialPersonPage>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}", ct);

    public Task<List<SocialPerson>?> GetFollowersAsync(string userId, CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/followers", ct);

    public Task<List<SocialPerson>?> GetFollowingAsync(string userId, CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/following", ct);

    /// <summary>
    /// Following a private profile makes a request: the result says which.
    /// </summary>
    public Task<FollowState?> FollowAsync(string userId, CancellationToken ct = default) =>
        SendAsync<FollowState>(ApiClients.Social, HttpMethod.Post, $"api/v1/people/{Uri.EscapeDataString(userId)}/follow", null, ct);

    public Task<List<SocialPerson>?> GetFollowRequestsAsync(CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, "api/v1/me/follow-requests", ct);

    public Task ApproveRequestAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Post, $"api/v1/me/follow-requests/{Uri.EscapeDataString(userId)}/approve", null, ct);

    public Task DeclineRequestAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/me/follow-requests/{Uri.EscapeDataString(userId)}", null, ct);

    public Task<List<SocialPerson>?> GetBlocksAsync(CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, "api/v1/me/blocks", ct);

    public Task BlockAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Post, $"api/v1/people/{Uri.EscapeDataString(userId)}/block", null, ct);

    public Task UnblockAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/people/{Uri.EscapeDataString(userId)}/block", null, ct);

    public Task<SharedList?> GetSharedListAsync(string userId, Guid listId, CancellationToken ct = default) =>
        GetAsync<SharedList>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/lists/{listId}", ct);

    /// <summary>
    /// The people the user follows (and can see) who follow, watch or rated this show.
    /// </summary>
    public Task<FriendsOnShow?> GetFriendsOnShowAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<FriendsOnShow>(ApiClients.Social, $"api/v1/shows/{showId}/friends", ct);

    /// <summary>
    /// Shows the user and someone else both follow or have started; null when the user can't see their activity.
    /// </summary>
    public Task<Together?> GetTogetherAsync(string userId, CancellationToken ct = default) =>
        GetAsync<Together>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/together", ct);

    /// <summary>
    /// The queue for an evening with someone else; null when the user can't see their activity.
    /// </summary>
    public Task<TonightTogether?> GetTonightTogetherAsync(string userId, int perShow = 8, CancellationToken ct = default) =>
        GetAsync<TonightTogether>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/tonight?perShow={perShow}", ct);

    public Task UnfollowAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/people/{Uri.EscapeDataString(userId)}/follow", null, ct);
}
