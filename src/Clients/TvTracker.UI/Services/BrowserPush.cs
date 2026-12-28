using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// Push in a browser: the browser's side of it is wwwroot/js/tvtracker.js in the web app, and Social.API is told of the
/// subscription as a device. As on a phone (<see cref="PushDevice"/>), push is the member's and not the browser's:
/// signing out ends the subscription, so the next member here isn't shown the last one's alerts.
/// </summary>
public sealed partial class BrowserPush(IJSRuntime js, NotificationsClient notifications, Branding brand, TimeProvider time, ILogger<BrowserPush> logger)
{
    /// <summary>
    /// The device this browser was last registered as, kept in the browser.
    /// </summary>
    public const string DeviceKey = "push.device";

    /// <summary>
    /// When this browser last told Social.API it is in use, kept in the browser.
    /// </summary>
    public const string SeenKey = "push.seen-at";

    // Kept from when the settings page asked, so that turning push on goes straight to the browser's question: some
    // browsers only ask it in the moment after a click.
    private string? _publicKey;

    /// <summary>
    /// How long signing out waits for the browser and the server; it goes on without them after that.
    /// </summary>
    public TimeSpan SignOutLimit { get; init; } = TimeSpan.FromSeconds(5);

    public async Task<PushStatus> GetStatusAsync()
    {
        try
        {
            _publicKey = await notifications.GetWebPushPublicKeyAsync();
            if (string.IsNullOrEmpty(_publicKey))
            {
                return new PushStatus(PushAccess.Unavailable);
            }
            return await js.InvokeAsync<string>("tvtracker.pushStatus", _publicKey) switch
            {
                "on" => new PushStatus(PushAccess.Available, await DeviceAsync()),
                "off" => new PushStatus(PushAccess.Available),
                "install" => new PushStatus(PushAccess.NeedsInstall),
                "blocked" => new PushStatus(PushAccess.Blocked),
                _ => new PushStatus(PushAccess.Unavailable)
            };
        }
        catch (Exception ex)
        {
            // Whatever it was: the rest of the settings page is still of use.
            StatusUnknown(logger, ex);
            return new PushStatus(PushAccess.Unavailable);
        }
    }

    /// <summary>
    /// Asks for permission, subscribes and registers the subscription. False when the browser refused.
    /// </summary>
    public async Task<bool> EnableAsync()
    {
        _publicKey ??= await notifications.GetWebPushPublicKeyAsync();
        if (string.IsNullOrEmpty(_publicKey)
            || await js.InvokeAsync<BrowserSubscription?>("tvtracker.subscribePush", _publicKey, brand.AppName) is not { } subscription)
        {
            return false;
        }

        var before = await DeviceAsync();
        var device = await notifications.RegisterDeviceAsync(
            new RegisterDevice(DevicePlatform.Web, subscription.Endpoint, subscription.P256dh, subscription.Auth, TurnOn: true));
        if (device is null)
        {
            return false;
        }
        await js.InvokeVoidAsync("tvtracker.setPreference", DeviceKey, device.Id.ToString());
        await KeepSeenAsync();
        if (before is { } old && old != device.Id)
        {
            // This browser under a subscription it no longer has. Left listed it does no harm, so this may fail.
            await TryAsync(ct => notifications.RemoveDeviceAsync(old, ct), CancellationToken.None);
        }
        return true;
    }

    /// <summary>
    /// Called as the site is opened: a browser with push on registers again once every
    /// <see cref="PushDevice.SeenEvery"/>, since a member may have so many devices and the one unseen longest makes way
    /// for another. Never asks the member anything, and never fails.
    /// </summary>
    public async Task RefreshAsync()
    {
        try
        {
            if (await DeviceAsync() is not { } device || await SeenLatelyAsync())
            {
                return;
            }
            // Only a device of the member's own. One they took off in settings stays off, and push that was turned on by
            // whoever was signed in here before isn't this member's to be given.
            if (await notifications.GetDevicesAsync() is { } devices && devices.Any(d => d.Id == device)
                && (_publicKey ??= await notifications.GetWebPushPublicKeyAsync()) is { Length: > 0 } key
                && await js.InvokeAsync<BrowserSubscription?>("tvtracker.pushSubscription", key) is { } subscription)
            {
                await notifications.RegisterDeviceAsync(new RegisterDevice(DevicePlatform.Web, subscription.Endpoint, subscription.P256dh, subscription.Auth,
                    Replaces: device));
            }
            await KeepSeenAsync();
        }
        catch (Exception ex)
        {
            // Whatever it was (signed out, no connection, a page already closed): the next visit tries again.
            NotSeen(logger, ex);
        }
    }

    private async Task<bool> SeenLatelyAsync() =>
        DateTimeOffset.TryParse(await js.InvokeAsync<string?>("tvtracker.getPreference", SeenKey), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen)
        && (time.GetUtcNow() - seen).Duration() < PushDevice.SeenEvery;

    private async Task KeepSeenAsync() =>
        await js.InvokeVoidAsync("tvtracker.setPreference", SeenKey, time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));

    /// <summary>
    /// Ends the subscription and takes this browser off the member's devices, before signing out. Each is tried whatever
    /// becomes of the other: either alone stops the alerts.
    /// </summary>
    public async Task ForgetAsync()
    {
        using var limit = new CancellationTokenSource(SignOutLimit);
        Guid? device = null;
        await TryAsync(async ct => device = await DeviceAsync(ct), limit.Token);
        await Task.WhenAll(
            TryAsync(async ct => await js.InvokeVoidAsync("tvtracker.unsubscribePush", ct), limit.Token),
            device is { } id ? TryAsync(ct => notifications.RemoveDeviceAsync(id, ct), limit.Token) : Task.CompletedTask);
        await TryAsync(async ct => await js.InvokeVoidAsync("tvtracker.setPreference", ct, DeviceKey, null), limit.Token);
    }

    private async Task<Guid?> DeviceAsync(CancellationToken ct = default) =>
        Guid.TryParse(await js.InvokeAsync<string?>("tvtracker.getPreference", ct, DeviceKey), out var id) ? id : null;

    private async Task TryAsync(Func<CancellationToken, Task> step, CancellationToken ct)
    {
        try
        {
            await step(ct);
        }
        catch (Exception ex)
        {
            // Whatever it was: nothing here may keep a member signed in.
            StepFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Whether this browser can have push couldn't be told")]
    private static partial void StatusUnknown(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "This browser didn't say that it is still in use; it will at the next visit")]
    private static partial void NotSeen(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Taking a browser off push failed in part")]
    private static partial void StepFailed(ILogger logger, Exception exception);

    private sealed record BrowserSubscription(string Endpoint, string P256dh, string Auth);
}
