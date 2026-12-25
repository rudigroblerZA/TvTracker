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
        (await GetAsync<InboxPage>(ApiClients.Notifications, "api/v1/inbox?unreadOnly=true&pageSize=1", ct, cacheForOffline: true,
            withPending: (saved, waiting) => Task.FromResult(Read(saved, waiting, unreadOnly: true))))?.UnreadCount ?? 0;

    public Task<InboxPage?> GetInboxAsync(bool unreadOnly = false, CancellationToken ct = default) =>
        GetAsync<InboxPage>(ApiClients.Notifications, $"api/v1/inbox?unreadOnly={unreadOnly.ToString().ToLowerInvariant()}", ct, cacheForOffline: true,
            withPending: (saved, waiting) => Task.FromResult(Read(saved, waiting, unreadOnly)));

    private const string InboxPath = "api/v1/inbox/";

    /// <summary>
    /// The saved inbox with what was marked read offline shown as read, and the unread count brought down by it. One
    /// marked read that the saved page doesn't hold is taken to have been unread: only an unread one can be marked.
    /// </summary>
    private static InboxPage? Read(InboxPage? saved, Waiting waiting, bool unreadOnly)
    {
        var marks = waiting.Queue.Where(c => c.Client == ApiClients.Notifications && c.Method == "POST" && c.Url.StartsWith(InboxPath, StringComparison.Ordinal))
            .Select(c => c.Url[InboxPath.Length..]).ToList();
        if (saved is null || marks.Count == 0)
        {
            return saved;
        }
        var all = marks.Contains("read-all");
        var ids = marks.Select(m => m.Split('/')).Where(m => m.Length == 2 && m[1] == "read" && Guid.TryParse(m[0], out _)).Select(m => Guid.Parse(m[0])).ToHashSet();
        var alreadyRead = saved.Items.Count(i => i.IsRead && ids.Contains(i.Id));
        var items = saved.Items.Select(i => all || ids.Contains(i.Id) ? i with { IsRead = true } : i).Where(i => !unreadOnly || !i.IsRead).ToList();
        return new InboxPage(items, all ? 0 : Math.Max(0, saved.UnreadCount - (ids.Count - alreadyRead)));
    }

    public Task MarkReadAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Notifications, HttpMethod.Post, $"api/v1/inbox/{id}/read", null, ct, queueIfOffline: true);

    public Task MarkAllReadAsync(CancellationToken ct = default) =>
        SendAsync(ApiClients.Notifications, HttpMethod.Post, "api/v1/inbox/read-all", null, ct, queueIfOffline: true);

    /// <summary>
    /// Has a test sent to the member now, every way alerts go out, and says what became of it on each.
    /// </summary>
    public Task<List<TestNotification>?> SendTestAsync(CancellationToken ct = default) =>
        SendAsync<List<TestNotification>>(ApiClients.Notifications, HttpMethod.Post, "api/v1/test", null, ct);

    public async Task<string?> GetWebPushPublicKeyAsync(CancellationToken ct = default) =>
        (await GetAsync<WebPushKey>(ApiClients.Notifications, "api/v1/webpush/public-key", ct))?.PublicKey;

    private sealed record WebPushKey(string PublicKey);
}
