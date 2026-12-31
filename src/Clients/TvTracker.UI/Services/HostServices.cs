namespace TvTracker.UI.Services;

// Services the shared UI needs from its host. The web app and the mobile app each implement them.

/// <summary>
/// Supplies the signed-in user's access token for API calls (null when signed out).
/// </summary>
public interface IAccessTokenProvider
{
    Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Starts sign-in and sign-out (Keycloak handles sign-up, password reset and external logins).
/// </summary>
public interface IAuthActions
{
    Task SignInAsync(string? returnUrl = null);

    Task SignOutAsync();
}

/// <summary>
/// Whether push can be turned on here: not at all (the device can't, or nothing is set up to send it), not until the
/// site is on the Home Screen and opened from there (an iPhone or iPad), not until the member allows it in the browser's
/// own settings, or yes.
/// </summary>
public enum PushAccess
{
    Unavailable,
    NeedsInstall,
    Blocked,
    Available
}

/// <param name="DeviceId">The device this one was registered as, when it still holds what push is sent to. It may have
/// been removed since, so it is on only while it is also among the member's devices.</param>
public record PushStatus(PushAccess Access, Guid? DeviceId = null);

/// <summary>
/// Platform features that differ between the browser and the phone.
/// </summary>
public interface IPlatformServices
{
    /// <summary>
    /// IANA timezone of this device/browser, used to suggest the profile timezone.
    /// </summary>
    Task<string?> GetDeviceTimeZoneAsync();

    /// <summary>
    /// Whether this device or browser can receive push notifications, and which registered device it is.
    /// </summary>
    Task<PushStatus> GetPushStatusAsync();

    /// <summary>
    /// Asks for permission and registers this device or browser for push. Returns true on success.
    /// </summary>
    Task<bool> EnablePushAsync();

    /// <summary>
    /// Called as the app opens on a page: where push is on, says now and then that this device is still in use. The web
    /// app does; the phone does it itself, also when it is only opened again (<see cref="PushDevice.RefreshAsync"/>).
    /// </summary>
    Task RefreshPushAsync() => Task.CompletedTask;

    /// <summary>
    /// Saves or shares a text file (used for the data export).
    /// </summary>
    Task SaveTextFileAsync(string fileName, string content);

    /// <summary>
    /// A setting kept on this device or browser (the spoiler shield); null when never set.
    /// </summary>
    Task<string?> GetPreferenceAsync(string key);

    /// <summary>
    /// Keeps a setting on this device or browser; null removes it.
    /// </summary>
    Task SetPreferenceAsync(string key, string? value);

    /// <summary>
    /// Keeps something half written over a sign-in that leaves the page (<see cref="Drafts"/>), for no longer than the
    /// browser's tab is open. Nothing to do on the phone, where signing in doesn't leave it.
    /// </summary>
    Task KeepDraftAsync(string key, string draft) => Task.CompletedTask;

    /// <summary>
    /// What was kept, which is then forgotten; null when nothing was.
    /// </summary>
    Task<string?> TakeDraftAsync(string key) => Task.FromResult<string?>(null);

    /// <summary>
    /// The web app's address, ending in "/", for links people open elsewhere (a list's link): the browser's own on the
    /// web, the configured one on the phone.
    /// </summary>
    string PublicWebAddress { get; }

    /// <summary>
    /// Whether a plan can be bought here through the payment provider's checkout. On the web, yes: it is another web
    /// page. Not in the phone app: the app stores require their own billing for a subscription bought inside an app,
    /// and don't allow sending people to another checkout, so there the plan page sells through the store
    /// (<see cref="IBillingService"/>) where Financials can check its purchases, and otherwise offers nothing to buy.
    /// </summary>
    bool SellsPlans => true;

    /// <summary>
    /// What an uploaded picture's path ("avatars/{userId}?v=…") is under, for an img to load it. The web app serves
    /// those paths itself, so there it is empty; the phone gives the gateway's address for Identity.API.
    /// </summary>
    string AvatarBase => "";

    /// <summary>
    /// Whether the main sections are a bar floating at the foot of the screen, where a thumb reaches, as Android apps
    /// have them, instead of links in the header. Only the Android app says so.
    /// </summary>
    bool BottomBar => false;

    /// <summary>
    /// Whether a signed-in member gets that bar on a narrow screen only, with the header's links staying on a wide one:
    /// the web app says so, since a browser is a phone or a desk and only the page's width tells which.
    /// </summary>
    bool BottomBarWhenNarrow => false;

    /// <summary>
    /// Whether this is a TV, worked with a remote from across the room: the arrows move the focus (tv.js), and the
    /// page is bigger with what has the focus plain to see (app.css, under html.tv). Only the Android app on a TV
    /// says so.
    /// </summary>
    bool Tv => false;

    /// <summary>
    /// Shares a link: the share sheet on a phone, else copies it. True when it was shared or copied.
    /// </summary>
    Task<bool> ShareLinkAsync(string title, string url);
}

/// <summary>
/// Offline support. The web app uses <see cref="OnlineOnly"/>; the mobile app stores responses and queues changes in SQLite.
/// </summary>
public interface IOfflineStore
{
    bool IsEnabled { get; }

    Task StoreResponseAsync(string key, string json);

    Task<string?> GetResponseAsync(string key);

    /// <summary>
    /// Queues a change made while offline, to be sent when the connection is back.
    /// </summary>
    Task EnqueueAsync(PendingRequest request);

    /// <summary>
    /// The changes still waiting to be sent, oldest first.
    /// </summary>
    Task<IReadOnlyList<QueuedChange>> GetQueueAsync() => Task.FromResult<IReadOnlyList<QueuedChange>>([]);

    /// <summary>
    /// Takes a change out of the queue: it was sent, or the service wouldn't have it.
    /// </summary>
    Task RemoveAsync(QueuedChange change) => Task.CompletedTask;
}

/// <summary>
/// A change in the queue, under the number the store keeps it by.
/// </summary>
public record QueuedChange(long Id, PendingRequest Request);

public record PendingRequest(string Client, string Method, string Url, string? Body, DateTimeOffset CreatedAtUtc);

public sealed class OnlineOnly : IOfflineStore
{
    public bool IsEnabled => false;
    public Task StoreResponseAsync(string key, string json) => Task.CompletedTask;
    public Task<string?> GetResponseAsync(string key) => Task.FromResult<string?>(null);
    public Task EnqueueAsync(PendingRequest request) => throw new NotSupportedException("Offline changes are not supported here.");
}
