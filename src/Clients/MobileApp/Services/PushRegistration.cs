using Microsoft.Extensions.Logging;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UiDevicePlatform = TvTracker.UI.Models.DevicePlatform;

namespace TvTracker.Mobile.Services;

/// <summary>
/// Keeps Notifications.API told of this device's push token. A token isn't for good: the push service replaces it
/// (a reinstall, restored app data, or in its own time), and what is sent to the old one goes nowhere. So the token
/// last registered is remembered, and compared again at each start and whenever the push service names a new one.
/// </summary>
public sealed class PushRegistration(IPushTokenProvider tokens, IServiceScopeFactory scopes, ILogger<PushRegistration> logger)
{
    /// <summary>The token Notifications.API was last given; absent until push is turned on on this device.</summary>
    private const string RegisteredKey = "push.registered-token";

    public bool IsConfigured => tokens.IsConfigured;

    /// <summary>
    /// Turning push on from the settings page: asks for the permission, then registers the token.
    /// </summary>
    public async Task<bool> EnableAsync()
    {
        if (await Permissions.RequestAsync<Permissions.PostNotifications>() != PermissionStatus.Granted)
        {
            return false;
        }
        return await tokens.GetTokenAsync() is { Length: > 0 } token && await RegisterAsync(token);
    }

    /// <summary>
    /// Registers the token again when it is no longer the one registered. Does nothing on a device where push was
    /// never turned on. <paramref name="token"/> is the new one when the push service has just named it.
    /// </summary>
    public async Task RefreshAsync(string? token = null)
    {
        if (!tokens.IsConfigured || Preferences.Default.Get<string?>(RegisteredKey, null) is not { } registered)
        {
            return;
        }
        token ??= await tokens.GetTokenAsync();
        if (token is not { Length: > 0 } || token == registered)
        {
            return;
        }
        try
        {
            await RegisterAsync(token);
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException or TaskCanceledException)
        {
            // Offline or signed out: what is remembered still differs from the token, so the next start tries again.
            logger.LogInformation(ex, "The new push token wasn't registered; it will be tried again at the next start");
        }
    }

    private async Task<bool> RegisterAsync(string token)
    {
        var platform = DeviceInfo.Platform == Microsoft.Maui.Devices.DevicePlatform.Android
            ? UiDevicePlatform.Android
            : UiDevicePlatform.iOS;
        await using var scope = scopes.CreateAsyncScope();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationsClient>();
        if (await notifications.RegisterDeviceAsync(new RegisterDevice(platform, token, null, null)) is null)
        {
            return false;
        }
        Preferences.Default.Set(RegisteredKey, token);
        return true;
    }
}
