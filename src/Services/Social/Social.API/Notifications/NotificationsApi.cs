using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Social.Data;
using TvTracker;

namespace Social.API.Notifications;

public record PreferencesDto(
    bool NewEpisodes,
    bool NewSeasons,
    bool StatusChanges,
    bool PushEnabled,
    bool WebPushEnabled,
    bool EmailEnabled,
    string? Email,
    TimeOnly? QuietHoursStart,
    TimeOnly? QuietHoursEnd,
    string TimeZone,
    bool WeeklyDigest = false,
    DayOfWeek DigestDay = DayOfWeek.Sunday,
    int DigestHour = 9,
    bool SeasonVerdicts = true);

public record UpdatePreferencesRequest(
    bool NewEpisodes,
    bool NewSeasons,
    bool StatusChanges,
    bool PushEnabled,
    bool WebPushEnabled,
    bool EmailEnabled,
    TimeOnly? QuietHoursStart,
    TimeOnly? QuietHoursEnd,
    bool? WeeklyDigest = null,
    DayOfWeek? DigestDay = null,
    int? DigestHour = null,
    bool? SeasonVerdicts = null);

/// <summary>
/// A digest as it would go out now (see <see cref="WeeklyDigest"/>).
/// </summary>
public record DigestDto(string Subject, IReadOnlyList<DigestSection> Sections);

public record ShowPreferenceDto(Guid ShowId, bool Muted);

public record UpdateShowPreferenceRequest(bool Muted);

/// <param name="Token">FCM/APNs token for Android/iOS, or the push subscription endpoint for web.</param>
/// <param name="Replaces">The device this token takes the place of, when the push service gave the phone a new one:
/// that device carries on under the new token. Left out, the token is a device of its own.</param>
/// <param name="TurnOn">The member has just asked for alerts here, so the way they go to this kind of device is turned
/// on with it. Not set when a device only registers again: the member may have turned that way off since.</param>
public record RegisterDeviceRequest(DevicePlatform Platform, string Token, string? P256dh, string? Auth, Guid? Replaces = null, bool TurnOn = false);

public record DeviceDto(Guid Id, DevicePlatform Platform, DateTime CreatedAtUtc);

public record InboxItemDto(Guid Id, NotificationKind Kind, string Title, string Body, string? Link, Guid ShowId, Guid? EpisodeId, DateTime CreatedAtUtc, bool IsRead);

public record InboxPageDto(IReadOnlyList<InboxItemDto> Items, int UnreadCount);

public static class NotificationsApi
{
    public static IEndpointRouteBuilder MapNotificationsApi(this IEndpointRouteBuilder app)
    {
        // The web app needs the VAPID public key before the user subscribes.
        app.MapGet("/api/v1/webpush/public-key", (IConfiguration config) =>
        {
            var key = WebPushOptions.From(config).PublicKey();
            return key is null ? Results.NotFound() : Results.Ok(new { publicKey = key });
        });

        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.MapGet("/preferences", GetPreferencesAsync);
        api.MapPut("/preferences", UpdatePreferencesAsync);
        api.MapGet("/shows/{showId:guid}/preferences", GetShowPreferenceAsync);
        api.MapPut("/shows/{showId:guid}/preferences", UpdateShowPreferenceAsync);

        api.MapGet("/devices", GetDevicesAsync);
        api.MapPost("/devices", RegisterDeviceAsync);
        api.MapDelete("/devices/{id:guid}", RemoveDeviceAsync);
        api.MapPost("/test", SendTestAsync).RequireRateLimiting(ClientRateLimiting.TestNotification);

        api.MapGet("/inbox", GetInboxAsync);
        api.MapPost("/inbox/{id:guid}/read", MarkReadAsync);
        api.MapPost("/inbox/read-all", MarkAllReadAsync);

        api.MapGet("/digest/preview", PreviewDigestAsync).RequireFeature(FeatureFlags.WeeklyDigest);

        return app;
    }

    private static async Task<Ok<PreferencesDto>> GetPreferencesAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var prefs = await GetOrCreateAsync(user, db, time, ct);
        return TypedResults.Ok(ToDto(prefs));
    }

    private static async Task<Ok<PreferencesDto>> UpdatePreferencesAsync(
        UpdatePreferencesRequest request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var prefs = await GetOrCreateAsync(user, db, time, ct);

        prefs.NewEpisodes = request.NewEpisodes;
        prefs.NewSeasons = request.NewSeasons;
        prefs.StatusChanges = request.StatusChanges;
        prefs.PushEnabled = request.PushEnabled;
        prefs.WebPushEnabled = request.WebPushEnabled;
        prefs.EmailEnabled = request.EmailEnabled;
        prefs.QuietHoursStart = request.QuietHoursStart;
        prefs.QuietHoursEnd = request.QuietHoursEnd;
        // Older clients don't send the digest fields; leave them as they are.
        prefs.WeeklyDigest = request.WeeklyDigest ?? prefs.WeeklyDigest;
        prefs.DigestDay = request.DigestDay ?? prefs.DigestDay;
        prefs.DigestHour = request.DigestHour is { } hour ? Math.Clamp(hour, 0, 23) : prefs.DigestHour;
        prefs.SeasonVerdicts = request.SeasonVerdicts ?? prefs.SeasonVerdicts;
        prefs.Email = user.GetConfirmedEmail() ?? prefs.Email;
        prefs.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToDto(prefs));
    }

    private static async Task<Ok<ShowPreferenceDto>> GetShowPreferenceAsync(Guid showId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var pref = await db.ShowPreferences.FindAsync([user.GetUserId(), showId], ct);
        return TypedResults.Ok(new ShowPreferenceDto(showId, pref?.Muted ?? false));
    }

    private static async Task<Ok<ShowPreferenceDto>> UpdateShowPreferenceAsync(
        Guid showId, UpdateShowPreferenceRequest request, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var pref = await db.ShowPreferences.FindAsync([userId, showId], ct);
        if (pref is null)
        {
            pref = new ShowPreference { UserId = userId, ShowId = showId };
            db.ShowPreferences.Add(pref);
        }

        pref.Muted = request.Muted;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new ShowPreferenceDto(showId, pref.Muted));
    }

    private static async Task<Ok<List<DeviceDto>>> GetDevicesAsync(ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var devices = await db.Devices.AsNoTracking()
            .Where(d => d.UserId == userId)
            .Select(d => new DeviceDto(d.Id, d.Platform, d.CreatedAtUtc))
            .ToListAsync(ct);
        return TypedResults.Ok(devices);
    }

    /// <summary>
    /// Registers (or re-registers) a device. A token moves to the signed-in user if it was registered by someone else.
    /// <para>A phone whose token changed names the device it had (<see cref="RegisterDeviceRequest.Replaces"/>), and
    /// that device takes the new token in this one call. When the member has since taken that device off, the answer is
    /// 410 and nothing is registered: removed stays removed, and the phone forgets it.</para>
    /// <para>A member has <see cref="MaxDevices"/> at most: one more takes the place of the one longest unseen.</para>
    /// </summary>
    private static async Task<Results<Ok<DeviceDto>, ValidationProblem, ProblemHttpResult>> RegisterDeviceAsync(
        RegisterDeviceRequest request, ClaimsPrincipal user, SocialContext db, NotificationHubPush push, HubRemovalSignal removed, TimeProvider time, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 1024)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["A device token is required."] });
        }
        if (request.Platform == DevicePlatform.Web && (string.IsNullOrWhiteSpace(request.P256dh) || string.IsNullOrWhiteSpace(request.Auth)))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["p256dh"] = ["Web push subscriptions need p256dh and auth keys."] });
        }
        if (request.Platform == DevicePlatform.Web && !WebPushOptions.IsPushService(request.Token))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["A web push subscription's address is a push service's: https, by name."] });
        }

        var userId = user.GetUserId();
        var now = time.GetUtcNow().UtcDateTime;

        // One registration of a member's at a time, so two at once can't both count a free place (MaxDevices).
        var device = await Apis.GroupsApi.InTransactionAsync(db, async () =>
        {
            await Apis.GroupsApi.LockAsync(db, $"devices-of:{userId}", ct);
            return await StoreDeviceAsync(request, user, userId, now, db, removed, time, ct);
        }, ct);
        if (device is null)
        {
            return TypedResults.Problem("The device this token replaces is no longer registered.", statusCode: StatusCodes.Status410Gone);
        }
        if (db.ChangeTracker.Entries<HubRemoval>().Any())
        {
            // Now that it is saved: a phone that made way is only then the worker's to find.
            removed.Raise();
        }
        await push.RegisterAsync(device, ct);

        return TypedResults.Ok(new DeviceDto(device.Id, device.Platform, device.CreatedAtUtc));
    }

    /// <summary>
    /// How many phones and browsers a member has alerts sent to. An alert is sent to each, so without an end to them one
    /// member's alerts would hold up everyone's, and a browser's address is anywhere its member says. Far more than
    /// anyone has: the one longest unseen makes way for the next.
    /// </summary>
    public const int MaxDevices = 20;

    /// <summary>
    /// The saving of <see cref="RegisterDeviceAsync"/>, inside its transaction. Null when the device the token replaces
    /// is no longer the member's.
    /// </summary>
    private static async Task<Device?> StoreDeviceAsync(
        RegisterDeviceRequest request, ClaimsPrincipal user, string userId, DateTime now, SocialContext db, HubRemovalSignal removed, TimeProvider time, CancellationToken ct)
    {
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Token == request.Token, ct);
        if (request.Replaces is { } replaces && device?.Id != replaces)
        {
            var replaced = await db.Devices.SingleOrDefaultAsync(d => d.Id == replaces && d.UserId == userId, ct);
            if (replaced is null)
            {
                return null;
            }
            if (device is not null)
            {
                // The new token was registered some other way first: that row gives way, as a token is one device's.
                await RemoveAsync(device, db, removed, ct);
            }
            device = replaced;
            device.Token = request.Token;
        }
        if (device is null)
        {
            device = new Device { Id = Guid.CreateVersion7(), UserId = userId, Token = request.Token, CreatedAtUtc = now };
            db.Devices.Add(device);
        }

        device.UserId = userId;
        device.Platform = request.Platform;
        device.P256dh = request.P256dh;
        device.Auth = request.Auth;
        device.LastSeenAtUtc = now;

        // The member's others, down to one fewer than they may have: those longest unseen go, as a removed device does.
        var deviceId = device.Id;
        var others = db.Devices.Where(d => d.UserId == userId && d.Id != deviceId);
        var tooMany = await others.CountAsync(ct) - (MaxDevices - 1);
        if (tooMany > 0)
        {
            foreach (var oldest in await others.OrderBy(d => d.LastSeenAtUtc).ThenBy(d => d.Id).Take(tooMany).ToListAsync(ct))
            {
                db.Devices.Remove(oldest);
                if (oldest.Platform != DevicePlatform.Web)
                {
                    db.HubRemovals.Add(new HubRemoval { DeviceId = oldest.Id, DueAtUtc = DateTime.UnixEpoch });
                }
            }
        }

        if (request.TurnOn)
        {
            var prefs = await FindOrAddAsync(user, db, time, ct);
            prefs.WebPushEnabled |= device.Platform == DevicePlatform.Web;
            prefs.PushEnabled |= device.Platform != DevicePlatform.Web;
            prefs.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(ct);
        return device;
    }

    private static async Task<Results<NoContent, NotFound>> RemoveDeviceAsync(
        Guid id, ClaimsPrincipal user, SocialContext db, HubRemovalSignal removed, CancellationToken ct)
    {
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == id && d.UserId == user.GetUserId(), ct);
        if (device is null)
        {
            return TypedResults.NotFound();
        }

        await RemoveAsync(device, db, removed, ct);
        return TypedResults.NoContent();
    }

    // A phone is taken off the push service by the HubRemovalWorker, so this doesn't wait on that service or fail with it.
    private static async Task RemoveAsync(Device device, SocialContext db, HubRemovalSignal removed, CancellationToken ct)
    {
        db.Devices.Remove(device);
        if (device.Platform != DevicePlatform.Web)
        {
            db.HubRemovals.Add(new HubRemoval { DeviceId = device.Id, DueAtUtc = DateTime.UnixEpoch });
        }
        await db.SaveChangesAsync(ct);
        removed.Raise();
    }

    private static async Task<Ok<TestResultDto[]>> SendTestAsync(ClaimsPrincipal user, SocialContext db, TestNotifier tests, TimeProvider time, CancellationToken ct)
    {
        var prefs = await GetOrCreateAsync(user, db, time, ct);
        var devices = await db.Devices.Where(d => d.UserId == prefs.UserId).Select(d => d.Platform).Distinct().ToListAsync(ct);
        return TypedResults.Ok(await tests.SendAsync(prefs, devices, ct));
    }

    private static async Task<Ok<InboxPageDto>> GetInboxAsync(
        ClaimsPrincipal user, SocialContext db, bool unreadOnly = false, int page = 1, int pageSize = 30, CancellationToken ct = default)
    {
        var userId = user.GetUserId();
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.Inbox.AsNoTracking().Where(i => i.UserId == userId);
        if (unreadOnly)
        {
            query = query.Where(i => i.ReadAtUtc == null);
        }

        var items = await query
            .OrderByDescending(i => i.CreatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(i => new InboxItemDto(i.Id, i.Kind, i.Title, i.Body, i.Link, i.ShowId, i.EpisodeId, i.CreatedAtUtc, i.ReadAtUtc != null))
            .ToListAsync(ct);

        var unread = await db.Inbox.CountAsync(i => i.UserId == userId && i.ReadAtUtc == null, ct);

        return TypedResults.Ok(new InboxPageDto(items, unread));
    }

    private static async Task<Results<NoContent, NotFound>> MarkReadAsync(Guid id, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow().UtcDateTime;
        var updated = await db.Inbox
            .Where(i => i.Id == id && i.UserId == userId && i.ReadAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReadAtUtc, now), ct);

        return updated > 0 || await db.Inbox.AnyAsync(i => i.Id == id && i.UserId == userId, ct)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();
    }

    private static async Task<NoContent> MarkAllReadAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow().UtcDateTime;
        await db.Inbox
            .Where(i => i.UserId == userId && i.ReadAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReadAtUtc, now), ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// What a member's export says of their alerts: a part of Social's export (<c>SocialApi.ExportAsync</c>).
    /// </summary>
    internal static async Task<object> ExportAsync(string userId, SocialContext db, CancellationToken ct)
    {
        var prefs = await db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, ct);
        var showPreferences = await db.ShowPreferences.AsNoTracking().Where(p => p.UserId == userId)
            .Select(p => new { p.ShowId, p.Muted }).ToListAsync(ct);

        return new
        {
            preferences = prefs is null ? null : ToDto(prefs),
            // Kept beside showPreferences, which says the same and more, for anything that reads an earlier export's shape.
            mutedShows = showPreferences.Where(p => p.Muted).Select(p => p.ShowId).ToList(),
            showPreferences,
            devices = await db.Devices.AsNoTracking().Where(d => d.UserId == userId)
                .Select(d => new { d.Platform, d.CreatedAtUtc, d.LastSeenAtUtc }).ToListAsync(ct),
            inbox = await db.Inbox.AsNoTracking().Where(i => i.UserId == userId).OrderBy(i => i.CreatedAtUtc)
                .Select(i => new { i.Title, i.Body, i.CreatedAtUtc, i.ReadAtUtc }).ToListAsync(ct)
        };
    }

    private static async Task<NotificationPreferences> GetOrCreateAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var prefs = await FindOrAddAsync(user, db, time, ct);
        await db.SaveChangesAsync(ct);
        return prefs;
    }

    /// <summary>
    /// The member's choices, or the first ones, which are the caller's to save.
    /// </summary>
    private static async Task<NotificationPreferences> FindOrAddAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var prefs = await db.NotificationPreferences.FindAsync([userId], ct);
        if (prefs is null)
        {
            prefs = new NotificationPreferences { UserId = userId, Email = user.GetConfirmedEmail(), UpdatedAtUtc = time.GetUtcNow().UtcDateTime };
            db.NotificationPreferences.Add(prefs);
        }
        return prefs;
    }

    private static PreferencesDto ToDto(NotificationPreferences p) =>
        new(p.NewEpisodes, p.NewSeasons, p.StatusChanges, p.PushEnabled, p.WebPushEnabled, p.EmailEnabled,
            p.Email, p.QuietHoursStart, p.QuietHoursEnd, p.TimeZone, p.WeeklyDigest, p.DigestDay, p.DigestHour, p.SeasonVerdicts);

    /// <summary>
    /// This week's digest for the caller as it would go out now, whether or not they've turned it on.
    /// </summary>
    private static async Task<Results<Ok<DigestDto>, ProblemHttpResult>> PreviewDigestAsync(ClaimsPrincipal user, SocialContext db,
            WeeklyDigest digests, TimeProvider time, CancellationToken ct)
    {
        var prefs = await GetOrCreateAsync(user, db, time, ct);
        try
        {
            var digest = await digests.BuildAsync(prefs, ct);
            return TypedResults.Ok(new DigestDto(digest.Subject, digest.Sections));
        }
        // The week ahead comes from the catalog; a preview without it would show a digest that isn't the one sent.
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return TypedResults.Problem("The catalog can't be reached right now; try again in a moment.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
