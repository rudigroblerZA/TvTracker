using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UiDevicePlatform = TvTracker.UI.Models.DevicePlatform;

namespace TvTracker.Mobile.Services;

/// <summary>
/// Supplies the platform push token (FCM on Android, APNs on iOS). Android's is <c>FirebasePushTokens</c>
/// (Platforms/Android), once the build names a Firebase project; an iPhone's needs an Apple push key and is not written,
/// so push is unavailable there.
/// </summary>
public interface IPushTokenProvider
{
    bool IsConfigured { get; }

    Task<string?> GetTokenAsync();
}

public sealed class NotConfiguredPushTokenProvider : IPushTokenProvider
{
    public bool IsConfigured => false;

    public Task<string?> GetTokenAsync() => Task.FromResult<string?>(null);
}

public sealed class MobilePlatformServices(IPushTokenProvider pushTokens, NotificationsClient notifications) : IPlatformServices
{
    /// <summary>
    /// Android has its main sections in a bar at the foot of the screen; the other platforms keep the header's links,
    /// and so does a TV, where there is no thumb for the bar to be near.
    /// </summary>
    public bool BottomBar => DeviceInfo.Platform == Microsoft.Maui.Devices.DevicePlatform.Android && !Tv;

    public bool Tv => IsTv;

    /// <summary>Whether this is a TV, for the code that has no <see cref="IPlatformServices"/> to ask.</summary>
    public static bool IsTv => DeviceInfo.Idiom == DeviceIdiom.TV;

    /// <summary>The page the app's window is showing, to put a dialog or another page over.</summary>
    public static Page? CurrentPage => Application.Current?.Windows.FirstOrDefault()?.Page;

    public Task<string?> GetDeviceTimeZoneAsync()
    {
        var local = TimeZoneInfo.Local;
        // .NET on Android/iOS reports IANA ids; on Windows convert to IANA.
        var id = local.HasIanaId ? local.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out var iana) ? iana : null;
        return Task.FromResult(id);
    }

    public Task<string?> GetPreferenceAsync(string key) =>
        Task.FromResult(Preferences.Default.ContainsKey(key) ? Preferences.Default.Get<string?>(key, null) : null);

    public Task SetPreferenceAsync(string key, string? value)
    {
        if (value is null)
        {
            Preferences.Default.Remove(key);
        }
        else
        {
            Preferences.Default.Set(key, value);
        }
        return Task.CompletedTask;
    }

    public bool SupportsPush => pushTokens.IsConfigured;

    public async Task<bool> EnablePushAsync()
    {
        var status = await Permissions.RequestAsync<Permissions.PostNotifications>();
        if (status != PermissionStatus.Granted)
        {
            return false;
        }

        var token = await pushTokens.GetTokenAsync();
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        var platform = DeviceInfo.Platform == Microsoft.Maui.Devices.DevicePlatform.Android
            ? UiDevicePlatform.Android
            : UiDevicePlatform.iOS;

        return await notifications.RegisterDeviceAsync(new RegisterDevice(platform, token, null, null)) is not null;
    }

    public string PublicWebAddress => MobileSettings.WebAddress.ToString();

    public bool SellsPlans => false;

    /// <summary>
    /// Uploaded pictures come from Identity.API through the gateway, which needs no sign-in for them.
    /// </summary>
    public string AvatarBase { get; } = new Uri(MobileSettings.BffAddress, "identity/api/v1/").AbsoluteUri;

    public async Task<bool> ShareLinkAsync(string title, string url)
    {
        await Share.Default.RequestAsync(new ShareTextRequest { Title = title, Uri = url });
        return true;
    }

    public async Task SaveTextFileAsync(string fileName, string content)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, fileName);
        await File.WriteAllTextAsync(path, content);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = $"{MobileSettings.AppName} data export",
            File = new ShareFile(path, "application/json")
        });
    }
}

/// <summary>
/// Turns tvtracker:// links into in-app navigation (handled by MainPage).
/// </summary>
public sealed class DeepLinkService
{
    private string? _pending;

    public event Action<string>? LinkReceived;

    /// <summary>
    /// A notification's page ("/groups/3") as the link the app opens (tvtracker://groups/3), or null when it names none.
    /// Only a path of the app's own is taken: a push message is not let open anything else.
    /// </summary>
    public static string? FromPush(string? link) =>
        link is { Length: > 1 } && link[0] == '/' && link[1] != '/' ? $"tvtracker:/{link}" : null;

    /// <summary>
    /// tvtracker://shows/{id} → "shows/{id}". Sign-in callbacks are handled by WebAuthenticator.
    /// </summary>
    public void Handle(Uri uri)
    {
        if (!string.Equals(uri.Scheme, "tvtracker", StringComparison.OrdinalIgnoreCase) || uri.Host == "callback")
        {
            return;
        }

        var path = $"{uri.Host}{uri.AbsolutePath}".TrimEnd('/');
        if (LinkReceived is null)
        {
            _pending = path;
        }
        else
        {
            LinkReceived(path);
        }
    }

    /// <summary>
    /// A link that arrived before the UI was ready (app opened from a link).
    /// </summary>
    public string? TakePending()
    {
        var path = _pending;
        _pending = null;
        return path;
    }
}
