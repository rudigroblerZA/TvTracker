using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// Supplies the platform push token (FCM on Android, APNs on iOS). Android's is the app's <c>FirebasePushTokens</c>,
/// once the build names a Firebase project; an iPhone's needs an Apple push key and is not written, so push is
/// unavailable there.
/// </summary>
public interface IPushTokenProvider
{
    bool IsConfigured { get; }

    Task<string?> GetTokenAsync();

    /// <summary>
    /// Gives the token up: the push service stops delivering to it, and the next one asked for is new.
    /// </summary>
    Task ForgetTokenAsync();
}

public sealed class NotConfiguredPushTokenProvider : IPushTokenProvider
{
    public bool IsConfigured => false;

    public Task<string?> GetTokenAsync() => Task.FromResult<string?>(null);

    public Task ForgetTokenAsync() => Task.CompletedTask;
}

/// <summary>
/// What a phone remembers of its push registration between starts: the app's preferences.
/// </summary>
public interface IPushMemory
{
    string? Read(string key);

    void Keep(string key, string value);

    void Forget(string key);
}

/// <summary>
/// Keeps Social.API told of this device's push token. A token isn't for good: the push service replaces it
/// (a reinstall, restored app data, or in its own time), and what is sent to the old one goes nowhere. So the token
/// last registered is remembered, and compared again at each start and whenever the push service names a new one.
/// <list type="bullet">
/// <item><b>Push is the member's, not the phone's:</b> signing out takes the device off their account and gives up the
/// token (<see cref="ForgetAsync"/>), so the next member to sign in here isn't shown the last one's alerts, and turns
/// push on for themselves.</item>
/// <item><b>Removed stays removed:</b> a device the member took off in settings isn't registered again when its token
/// changes: the phone names the device the new token replaces, Social.API answers that it is gone, and the phone
/// forgets it.</item>
/// <item><b>Here, not in the app:</b> it has nothing of the phone's own in it (the permission prompt is the app's
/// <c>PushRegistration</c>), so it is tested without one (<c>PushDeviceTests</c>).</item>
/// </list>
/// </summary>
public sealed partial class PushDevice(IPushTokenProvider tokens, IPushMemory memory, IServiceScopeFactory scopes, DevicePlatform platform, ILogger<PushDevice> logger) : IDisposable
{
    /// <summary>The token Social.API was last given; absent until push is turned on on this device.</summary>
    public const string RegisteredKey = "push.registered-token";

    /// <summary>The device Social.API made of it. Absent on a phone that registered before this was kept.</summary>
    public const string DeviceKey = "push.registered-device";

    private readonly SemaphoreSlim refreshing = new(1, 1);

    public bool IsConfigured => tokens.IsConfigured;

    /// <summary>
    /// Turning push on, once the phone allows notifications: registers the token.
    /// </summary>
    public async Task<bool> EnableAsync()
    {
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
            NotTakenOff(logger, ex);
        }
        await tokens.ForgetTokenAsync();
        Forget();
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
            // One call: the device it had carries on under the new token, or was taken off and stays off.
            await RegisterAsync(scope.ServiceProvider.GetRequiredService<NotificationsClient>(), token, replaces: DeviceOf());
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Gone)
        {
            // The member took this device off in settings: push stays off here until they turn it on again.
            Forget();
        }
        catch (Exception ex) when (Unreachable(ex))
        {
            // Offline or signed out: what is remembered still differs from the token, so the next start tries again.
            NotRegistered(logger, ex);
        }
        finally
        {
            refreshing.Release();
        }
    }

    private string? Registered() => memory.Read(RegisteredKey);

    /// <summary>Offline, or no longer signed in: the server couldn't be asked.</summary>
    private static bool Unreachable(Exception ex) => ex is HttpRequestException or SignInRequiredException or TaskCanceledException;

    private Guid? DeviceOf() => Guid.TryParse(memory.Read(DeviceKey), out var id) ? id : null;

    private void Forget()
    {
        memory.Forget(RegisteredKey);
        memory.Forget(DeviceKey);
    }

    private async Task<bool> RegisterAsync(NotificationsClient notifications, string token, Guid? replaces = null)
    {
        if (await notifications.RegisterDeviceAsync(new RegisterDevice(platform, token, null, null, replaces)) is not { } device)
        {
            return false;
        }
        memory.Keep(RegisteredKey, token);
        memory.Keep(DeviceKey, device.Id.ToString());
        return true;
    }

    public void Dispose() => refreshing.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "The device wasn't taken off the account; its token is given up all the same")]
    private static partial void NotTakenOff(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "The new push token wasn't registered; it will be tried again at the next start")]
    private static partial void NotRegistered(ILogger logger, Exception ex);
}
