using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class NotificationsClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<NotificationPreferences?> GetPreferencesAsync(CancellationToken ct = default) =>
        GetAsync<NotificationPreferences>(ApiClients.Notifications, "api/v1/preferences", ct);

    /// <summary>
    /// This week's digest as it would go out now.
    /// </summary>
    public Task<DigestPreview?> GetDigestPreviewAsync(CancellationToken ct = default) =>
        GetAsync<DigestPreview>(ApiClients.Notifications, "api/v1/digest/preview", ct);

    public Task<NotificationPreferences?> UpdatePreferencesAsync(UpdateNotificationPreferences update, CancellationToken ct = default) =>
        SendAsync<NotificationPreferences>(ApiClients.Notifications, HttpMethod.Put, "api/v1/preferences", update, ct);

    public Task<ShowNotificationPreference?> GetShowPreferenceAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowNotificationPreference>(ApiClients.Notifications, $"api/v1/shows/{showId}/preferences", ct, cacheForOffline: true);

    public Task SetShowMutedAsync(Guid showId, bool muted, CancellationToken ct = default) =>
        SendAsync(ApiClients.Notifications, HttpMethod.Put, $"api/v1/shows/{showId}/preferences", new { muted }, ct);

    public Task<RegisteredDevice?> RegisterDeviceAsync(RegisterDevice device, CancellationToken ct = default) =>
        SendAsync<RegisteredDevice>(ApiClients.Notifications, HttpMethod.Post, "api/v1/devices", device, ct);

    public Task<List<RegisteredDevice>?> GetDevicesAsync(CancellationToken ct = default) =>
        GetAsync<List<RegisteredDevice>>(ApiClients.Notifications, "api/v1/devices", ct);

    public Task RemoveDeviceAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Notifications, HttpMethod.Delete, $"api/v1/devices/{id}", null, ct);

    /// <summary>
    /// How many notifications are unread: the inbox's count, asked for with a page of one so the items aren't sent. The
    /// last answer is kept for when there's no connection.
    /// </summary>
    public async Task<int> GetUnreadCountAsync(CancellationToken ct = default) =>
        (await GetAsync<InboxPage>(ApiClients.Notifications, "api/v1/inbox?unreadOnly=true&pageSize=1", ct, cacheForOffline: true))?.UnreadCount ?? 0;

    public Task<InboxPage?> GetInboxAsync(bool unreadOnly = false, CancellationToken ct = default) =>
        GetAsync<InboxPage>(ApiClients.Notifications, $"api/v1/inbox?unreadOnly={unreadOnly.ToString().ToLowerInvariant()}", ct, cacheForOffline: true);

    public Task MarkReadAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Notifications, HttpMethod.Post, $"api/v1/inbox/{id}/read", null, ct, queueIfOffline: true);

    public Task MarkAllReadAsync(CancellationToken ct = default) =>
        SendAsync(ApiClients.Notifications, HttpMethod.Post, "api/v1/inbox/read-all", null, ct, queueIfOffline: true);

    public async Task<string?> GetWebPushPublicKeyAsync(CancellationToken ct = default) =>
        (await GetAsync<WebPushKey>(ApiClients.Notifications, "api/v1/webpush/public-key", ct))?.PublicKey;

    private sealed record WebPushKey(string PublicKey);
}
