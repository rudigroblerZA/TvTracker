using System.Globalization;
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
    /// Gives the token up: the push service stops delivering to it, and the next one asked for is new. False when that
    /// couldn't be done (no connection), so the token still works.
    /// </summary>
    Task<bool> ForgetTokenAsync();
}

public sealed class NotConfiguredPushTokenProvider : IPushTokenProvider
{
    public bool IsConfigured => false;

    public Task<string?> GetTokenAsync() => Task.FromResult<string?>(null);

    public Task<bool> ForgetTokenAsync() => Task.FromResult(true);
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
/// push on for themselves. Without a connection the token can't be given up yet, so that it is still to be is
/// remembered, and done at the next start or when the connection returns (<see cref="RefreshAsync"/>).</item>
/// <item><b>One thing at a time:</b> registering, refreshing and signing out take turns, and signing out cuts short
/// what is under way, so a registration can't finish behind it.</item>
/// <item><b>Removed stays removed:</b> a device the member took off in settings isn't registered again when its token
/// changes: the phone names the device the new token replaces, Social.API answers that it is gone, and the phone
/// forgets it.</item>
/// <item><b>In use:</b> a member may have so many devices, and the one Social.API heard from longest ago makes way for
/// another. So a phone registers again though its token is the same, once every <see cref="SeenEvery"/>.</item>
/// <item><b>Here, not in the app:</b> it has nothing of the phone's own in it (the permission prompt is the app's
/// <c>MobilePlatformServices</c>), so it is tested without one (<c>PushDeviceTests</c>).</item>
/// </list>
/// </summary>
public sealed partial class PushDevice(IPushTokenProvider tokens, IPushMemory memory, IServiceScopeFactory scopes, DevicePlatform platform, TimeProvider time, ILogger<PushDevice> logger) : IDisposable
{
    /// <summary>The token Social.API was last given; absent until push is turned on on this device.</summary>
    public const string RegisteredKey = "push.registered-token";

    /// <summary>The device Social.API made of it. Absent on a phone that registered before this was kept.</summary>
    public const string DeviceKey = "push.registered-device";

    /// <summary>There while a signed-out member's token still works and is to be given up.</summary>
    public const string GiveUpKey = "push.token-to-give-up";

    /// <summary>
    /// There while a registration's answer hasn't been heard: Social.API may have the token all the same, also when
    /// the app was closed meanwhile.
    /// </summary>
    public const string RegisteringKey = "push.registering";

    /// <summary>When Social.API last had a registration from this phone. Absent on one that registered before this was kept.</summary>
    public const string SeenKey = "push.registered-at";

    /// <summary>
    /// How often a phone in use says so. Not at every start: an alert can start the app too, on every follower's phone at once.
    /// </summary>
    public static readonly TimeSpan SeenEvery = TimeSpan.FromDays(1);

    private readonly SemaphoreSlim turn = new(1, 1);

    /// <summary>Cancelled, and replaced, by a sign-out: what was under way was for the member who is leaving.</summary>
    private CancellationTokenSource member = new();

    public bool IsConfigured => tokens.IsConfigured;

    /// <summary>
    /// The device this phone was last registered as; null while it isn't.
    /// </summary>
    public Guid? DeviceId => Guid.TryParse(memory.Read(DeviceKey), out var id) ? id : null;

    /// <summary>
    /// How long signing out waits for the network, all told. What isn't done by then is left for later.
    /// </summary>
    public TimeSpan SignOutLimit { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Turning push on, once the phone allows notifications: registers the token.
    /// </summary>
    public async Task<bool> EnableAsync()
    {
        var ct = member.Token;
        if (!await TakeTurnAsync(ct))
        {
            return false;
        }
        try
        {
            // The last member's token goes first, so this one doesn't share it.
            if (!await GiveUpAsync(ct) || await tokens.GetTokenAsync().WaitAsync(ct) is not { Length: > 0 } token)
            {
                return false;
            }
            return await RegisterAsync(token, replaces: null, turnOn: true, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>
    /// Signing out: takes this device off the member's account while they are still signed in, and gives the token up
    /// so nothing sent to it arrives whether or not Social.API was reached. Takes <see cref="SignOutLimit"/> at most,
    /// and never fails. Safe to call again once signed out, which is how a sign-out the app didn't choose is covered.
    /// </summary>
    public async Task ForgetAsync()
    {
        await Interlocked.Exchange(ref member, new CancellationTokenSource()).CancelAsync();
        // What was under way stops at once, so the turn comes at once.
        await turn.WaitAsync();
        try
        {
            if (Registered() is null && memory.Read(RegisteringKey) is null)
            {
                return;
            }
            var device = DeviceId;
            // Set down before anything is asked: were the app closed half way, the next start gives the token up.
            memory.Keep(GiveUpKey, "yes");
            Forget();

            using var limit = new CancellationTokenSource(SignOutLimit);
            await Task.WhenAll(TakeOffAsync(device, limit.Token), GiveUpAsync(limit.Token));
        }
        catch (OperationCanceledException)
        {
            // Out of time: the token is still set down as to be given up.
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>
    /// Called at each start, when the app is opened again, when the connection returns, and when the push service names a new token
    /// (<paramref name="token"/>). Gives up a token a sign-out couldn't, and registers the token again when it is no
    /// longer the one registered, or to say this phone is still in use (<see cref="SeenEvery"/>). Asks nothing on a device where push was never turned on.
    /// </summary>
    public async Task RefreshAsync(string? token = null)
    {
        if (!tokens.IsConfigured)
        {
            return;
        }
        var ct = member.Token;
        if (!await TakeTurnAsync(ct))
        {
            return;
        }
        try
        {
            if (!await GiveUpAsync(ct) || Registered() is not { } registered)
            {
                return;
            }
            token ??= await tokens.GetTokenAsync().WaitAsync(ct);
            if (token is not { Length: > 0 } || (token == registered && !IsDueToBeSeen()))
            {
                return;
            }
            // One call: the device it had carries on under this token, or was taken off and stays off.
            await RegisterAsync(token, replaces: DeviceId, turnOn: false, ct);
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
            turn.Release();
        }
    }

    /// <summary>
    /// Waits for the turn. False when a sign-out came first, and the turn isn't held.
    /// </summary>
    private async Task<bool> TakeTurnAsync(CancellationToken ct)
    {
        try
        {
            await turn.WaitAsync(ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gives the token up if a sign-out left it to be. False when it still can't be.
    /// </summary>
    private async Task<bool> GiveUpAsync(CancellationToken ct)
    {
        if (memory.Read(GiveUpKey) is null)
        {
            return true;
        }
        if (!await tokens.ForgetTokenAsync().WaitAsync(ct))
        {
            return false;
        }
        memory.Forget(GiveUpKey);
        return true;
    }

    private async Task TakeOffAsync(Guid? device, CancellationToken limit)
    {
        if (device is null)
        {
            return;
        }
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<NotificationsClient>().RemoveDeviceAsync(device.Value, limit);
        }
        catch (Exception ex)
        {
            // Whatever it was: signing out goes on.
            NotTakenOff(logger, ex);
        }
    }

    private string? Registered() => memory.Read(RegisteredKey);

    /// <summary>Offline, or no longer signed in: the server couldn't be asked.</summary>
    private static bool Unreachable(Exception ex) => ex is HttpRequestException or SignInRequiredException or OperationCanceledException;

    private void Forget()
    {
        memory.Forget(RegisteredKey);
        memory.Forget(DeviceKey);
        memory.Forget(SeenKey);
        memory.Forget(RegisteringKey);
    }

    /// <summary>
    /// Whether it is time to say this phone is in use. Not when it doesn't know its device: with none to name,
    /// registering would put back one the member took off.
    /// </summary>
    private bool IsDueToBeSeen() => DeviceId is not null
        && !SeenLately(memory.Read(SeenKey), time.GetUtcNow());

    /// <summary>
    /// When a phone or browser last said it is in use, as it keeps it; read back by <see cref="SeenLately"/>.
    /// </summary>
    internal static string SeenStamp(DateTimeOffset now) => now.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether that was less than <see cref="SeenEvery"/> ago. Not when it is that far ahead: the clock was put back.
    /// </summary>
    internal static bool SeenLately(string? stamp, DateTimeOffset now) =>
        DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen)
        && (now - seen).Duration() < SeenEvery;

    private async Task<bool> RegisterAsync(string token, Guid? replaces, bool turnOn, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        memory.Keep(RegisteringKey, "yes");
        var device = await scope.ServiceProvider.GetRequiredService<NotificationsClient>()
            .RegisterDeviceAsync(new RegisterDevice(platform, token, null, null, replaces, turnOn), ct);
        memory.Forget(RegisteringKey);
        if (device is null)
        {
            return false;
        }
        memory.Keep(RegisteredKey, token);
        memory.Keep(DeviceKey, device.Id.ToString());
        memory.Keep(SeenKey, SeenStamp(time.GetUtcNow()));
        return true;
    }

    public void Dispose()
    {
        turn.Dispose();
        member.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The device wasn't taken off the account; its token is given up all the same, now or once there is a connection")]
    private static partial void NotTakenOff(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "The push token wasn't registered; it will be tried again at the next start")]
    private static partial void NotRegistered(ILogger logger, Exception ex);
}
