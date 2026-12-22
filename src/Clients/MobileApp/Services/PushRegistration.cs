using Microsoft.Extensions.Logging;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UiDevicePlatform = TvTracker.UI.Models.DevicePlatform;

namespace TvTracker.Mobile.Services;

/// <summary>
/// Keeps Social.API told of this device's push token. A token isn't for good: the push service replaces it
/// (a reinstall, restored app data, or in its own time), and what is sent to the old one goes nowhere. So the token
/// last registered is remembered, and compared again at each start and whenever the push service names a new one.
/// <list type="bullet">
/// <item><b>Push is the member's, not the phone's:</b> signing out takes the device off their account and gives up the
/// token (<see cref="ForgetAsync"/>), so the next member to sign in here isn't shown the last one's alerts, and turns
/// push on for themselves.</item>
/// <item><b>Removed stays removed:</b> a device the member took off in settings isn't registered again when its token
/// changes; the phone finds it gone and forgets it.</item>
/// </list>
/// </summary>
public sealed class PushRegistration(IPushTokenProvider tokens, IServiceScopeFactory scopes, ILogger<PushRegistration> logger)
{
    /// <summary>The token Social.API was last given; absent until push is turned on on this device.</summary>
    private const string RegisteredKey = "push.registered-token";

    /// <summary>The device Social.API made of it. Absent on a phone that registered before this was kept.</summary>
    private const string DeviceKey = "push.registered-device";

    private readonly SemaphoreSlim refreshing = new(1, 1);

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
        if (await tokens.GetTokenAsync() is not { Length: > 0 } token)
        {
            return false;
        }
        await using var scope = scopes.CreateAsyncScope();
        return await RegisterAsync(scope.ServiceProvider.GetRequiredService<NotificationsClient>(), token);
    }

    /// <summary>
    /// Signing out: takes this device off the member's account while they are still signed in, gives the token up so
    /// nothing sent to it arrives whether or not the server was reached, and forgets both. Safe to call again once
    /// signed out (the server then isn't asked), which is how a sign-out the app didn't choose is covered.
    /// </summary>
    public async Task ForgetAsync()
    {
        if (Registered() is null)
        {
            return;
        }
        try
        {
            if (DeviceOf() is { } device)
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationsClient>().RemoveDeviceAsync(device);
            }
        }
        catch (Exception ex) when (Unreachable(ex))
        {
            logger.LogInformation(ex, "The device wasn't taken off the account; its token is given up all the same");
        }
        await tokens.ForgetTokenAsync();
        Forget();
    }

    private static string? Registered() => Preferences.Default.Get<string?>(RegisteredKey, null);

    /// <summary>Offline, or no longer signed in: the server couldn't be asked.</summary>
    private static bool Unreachable(Exception ex) => ex is HttpRequestException or SignInRequiredException or TaskCanceledException;

    private static Guid? DeviceOf() => Guid.TryParse(Preferences.Default.Get<string?>(DeviceKey, null), out var id) ? id : null;

    private static void Forget()
    {
        Preferences.Default.Remove(RegisteredKey);
        Preferences.Default.Remove(DeviceKey);
    }

    /// <summary>
    /// Registers the token again when it is no longer the one registered. Does nothing on a device where push was
    /// never turned on. <paramref name="token"/> is the new one when the push service has just named it.
    /// </summary>
    public async Task RefreshAsync(string? token = null)
    {
        if (!tokens.IsConfigured || Registered() is null)
        {
            return;
        }
        token ??= await tokens.GetTokenAsync();
        // One at a time: the start-up's look and the push service naming a new token can come together (after a
        // reinstall, say), and the second finds the first has done it.
        await refreshing.WaitAsync();
        try
        {
            if (token is not { Length: > 0 } || token == Registered() || Registered() is null)
            {
                return;
            }
            await using var scope = scopes.CreateAsyncScope();
            var notifications = scope.ServiceProvider.GetRequiredService<NotificationsClient>();
            var was = DeviceOf();
            if (was is not null)
            {
                if (await notifications.GetDevicesAsync() is not { } devices)
                {
                    // Not known whether it is still theirs: the next start asks again.
                    return;
                }
                if (devices.All(d => d.Id != was))
                {
                    // The member took this device off in settings: push stays off here until they turn it on again.
                    Forget();
                    return;
                }
            }
            if (await RegisterAsync(notifications, token) && was is not null && was != DeviceOf())
            {
                // The old token's device is of no more use.
                await notifications.RemoveDeviceAsync(was.Value);
            }
        }
        catch (Exception ex) when (Unreachable(ex))
        {
            // Offline or signed out: what is remembered still differs from the token, so the next start tries again.
            logger.LogInformation(ex, "The new push token wasn't registered; it will be tried again at the next start");
        }
        finally
        {
            refreshing.Release();
        }
    }

    private static async Task<bool> RegisterAsync(NotificationsClient notifications, string token)
    {
        var platform = DeviceInfo.Platform == Microsoft.Maui.Devices.DevicePlatform.Android
            ? UiDevicePlatform.Android
            : UiDevicePlatform.iOS;
        if (await notifications.RegisterDeviceAsync(new RegisterDevice(platform, token, null, null)) is not { } device)
        {
            return false;
        }
        Preferences.Default.Set(RegisteredKey, token);
        Preferences.Default.Set(DeviceKey, device.Id.ToString());
        return true;
    }
}
