using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using Azure;
using Azure.Communication.Email;
using Microsoft.Azure.NotificationHubs;
using Microsoft.EntityFrameworkCore;
using Social.Data;
using WebPush;

namespace Social.API.Notifications;

public record SendResult(bool Success, string? Error = null)
{
    public static readonly SendResult Ok = new(true);
}

/// <summary>
/// Sends one delivery on one channel.
/// </summary>
public interface IChannelSender
{
    DeliveryChannel Channel { get; }

    /// <summary>
    /// Whether there is anything to send with. Without it a sender logs what it would have sent and calls that sent.
    /// </summary>
    bool IsConfigured { get; }

    Task<SendResult> SendAsync(Delivery delivery, CancellationToken ct);
}

public sealed class NotificationHubOptions
{
    public string? ConnectionString { get; set; }
    public string HubName { get; set; } = "tvtracker";
}

/// <summary>
/// Mobile push through Azure Notification Hubs. Each device is an installation tagged "user:{id}",
/// so one send reaches all of a user's phones. Without a connection string it only logs.
/// </summary>
public sealed partial class NotificationHubPush(SocialContext db, IConfiguration configuration, ILogger<NotificationHubPush> logger) : IChannelSender
{
    // Made when first used: a connection string that can't be read fails the push that needs it, not whoever is given
    // this (the handler that erases members among them).
    private readonly Lazy<NotificationHubClient?> _client = new(() => CreateClient(configuration));

    public DeliveryChannel Channel => DeliveryChannel.Push;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["NotificationHubs:ConnectionString"]);

    public async Task RegisterAsync(Device device, CancellationToken ct)
    {
        if (device.Platform == DevicePlatform.Web || _client.Value is not { } client)
        {
            DeviceStoredOnly(logger, device.Id);
            return;
        }

        var installation = new Installation
        {
            InstallationId = device.Id.ToString(),
            Platform = device.Platform == DevicePlatform.Android ? NotificationPlatform.FcmV1 : NotificationPlatform.Apns,
            PushChannel = device.Token,
            Tags = [UserTag(device.UserId)]
        };
        await client.CreateOrUpdateInstallationAsync(installation, ct);
    }

    public async Task UnregisterAsync(Device device, CancellationToken ct)
    {
        if (device.Platform == DevicePlatform.Web || _client.Value is not { } client)
        {
            return;
        }
        await client.DeleteInstallationAsync(device.Id.ToString(), ct);
    }

    /// <summary>
    /// Takes a device off the hub if the hub will have it; a failure is logged and goes no further. For erasing a
    /// member, which mustn't wait on another company's service: nothing is sent to their tag once their rows are gone.
    /// </summary>
    public async Task TryUnregisterAsync(Device device, CancellationToken ct)
    {
        try
        {
            await UnregisterAsync(device, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            NotUnregistered(logger, ex, device.Id);
        }
    }

    public async Task<SendResult> SendAsync(Delivery delivery, CancellationToken ct)
    {
        var item = delivery.InboxItem;
        if (_client.Value is not { } client)
        {
            PushNotConfigured(logger, delivery.UserId, item.Title, item.Body);
            return SendResult.Ok;
        }

        var platforms = await db.Devices.Where(d => d.UserId == delivery.UserId).Select(d => d.Platform).Distinct().ToListAsync(ct);
        var tag = UserTag(delivery.UserId);

        if (platforms.Contains(DevicePlatform.Android))
        {
            var fcm = JsonSerializer.Serialize(new
            {
                message = new
                {
                    notification = new { title = item.Title, body = item.Body },
                    data = new { link = item.Link ?? "" }
                }
            });
            await client.SendFcmV1NativeNotificationAsync(fcm, tag, ct);
        }

        if (platforms.Contains(DevicePlatform.iOS))
        {
            var apns = JsonSerializer.Serialize(new
            {
                aps = new { alert = new { title = item.Title, body = item.Body }, sound = "default" },
                link = item.Link ?? ""
            });
            await client.SendAppleNativeNotificationAsync(apns, tag, ct);
        }

        return SendResult.Ok;
    }

    private static NotificationHubClient? CreateClient(IConfiguration configuration)
    {
        var options = configuration.GetSection("NotificationHubs").Get<NotificationHubOptions>() ?? new NotificationHubOptions();
        return string.IsNullOrWhiteSpace(options.ConnectionString)
            ? null
            : NotificationHubClient.CreateClientFromConnectionString(options.ConnectionString, options.HubName);
    }

    private static string UserTag(string userId) => $"user:{userId}";

    [LoggerMessage(Level = LogLevel.Error, Message = "Device {DeviceId} couldn't be taken off Notification Hubs; its installation of that id is left there")]
    private static partial void NotUnregistered(ILogger logger, Exception ex, Guid deviceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification Hubs not configured; device {DeviceId} stored only")]
    private static partial void DeviceStoredOnly(ILogger logger, Guid deviceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[push not configured] To {UserId}: {Title} — {Body}")]
    private static partial void PushNotConfigured(ILogger logger, string userId, string title, string body);
}

public sealed class WebPushOptions
{
    /// <summary>
    /// The VAPID private key: 32 random bytes, base64url. The public key browsers subscribe with comes from it
    /// (<see cref="PublicKey"/>), so it is the only one to set. Changing it ends every browser's push until its
    /// member turns it on again.
    /// </summary>
    public string? PrivateKey { get; set; }

    /// <summary>
    /// "mailto:" address or site URL identifying the sender to push services.
    /// </summary>
    public string Subject { get; set; } = "mailto:admin@tvtracker.local";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(PrivateKey);

    /// <summary>
    /// The public key as browsers take it (the uncompressed point, base64url); null when push isn't configured.
    /// </summary>
    public string? PublicKey()
    {
        if (!IsConfigured)
        {
            return null;
        }
        try
        {
            using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = Base64Url.DecodeFromChars(PrivateKey!.Trim()) });
            var point = key.ExportParameters(includePrivateParameters: false).Q;
            return Base64Url.EncodeToString([4, .. point.X!, .. point.Y!]);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new InvalidOperationException("WebPush:PrivateKey isn't a VAPID private key: 32 bytes, base64url (43 characters).", ex);
        }
    }

    public static WebPushOptions From(IConfiguration configuration) => configuration.GetSection("WebPush").Get<WebPushOptions>() ?? new WebPushOptions();

    /// <summary>
    /// Whether a member may have alerts sent to this address: https, by name, on the usual port. The address is the
    /// browser's word, and Social.API posts to it, so it can't be let name a service inside the deployment. Push services
    /// aren't listed by name, since browsers move between them.
    /// </summary>
    public static bool IsPushService(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri is { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns, UserInfo: "" }
        && uri.Host.TrimEnd('.').Contains('.');
}

/// <summary>
/// Browser push (VAPID). Subscriptions the push service reports as gone are removed.
/// </summary>
public sealed partial class WebPushSender(SocialContext db, IConfiguration configuration, IHttpClientFactory clients, ILogger<WebPushSender> logger)
    : IChannelSender
{
    public const string ClientName = "webpush";

    private readonly WebPushOptions _options = WebPushOptions.From(configuration);

    public DeliveryChannel Channel => DeliveryChannel.WebPush;

    public bool IsConfigured => _options.IsConfigured;

    public async Task<SendResult> SendAsync(Delivery delivery, CancellationToken ct)
    {
        var item = delivery.InboxItem;
        if (!_options.IsConfigured)
        {
            WebPushNotConfigured(logger, delivery.UserId, item.Title, item.Body);
            return SendResult.Ok;
        }

        var devices = await db.Devices.Where(d => d.UserId == delivery.UserId && d.Platform == DevicePlatform.Web).ToListAsync(ct);
        var payload = JsonSerializer.Serialize(new { title = item.Title, body = item.Body, link = item.Link });
        var vapid = new VapidDetails(_options.Subject, _options.PublicKey(), _options.PrivateKey!.Trim());
        using var http = clients.CreateClient(ClientName);
        using var client = new WebPushClient(http);
        var gone = new ConcurrentBag<Device>();
        var sent = 0;

        // Side by side, so a browser whose push service is slow or refuses doesn't hold up or cost the member's others.
        await Parallel.ForEachAsync(devices, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = CancellationToken.None }, async (device, _) =>
        {
            if (!WebPushOptions.IsPushService(device.Token))
            {
                // Registered before addresses were checked.
                gone.Add(device);
                return;
            }
            try
            {
                await client.SendNotificationAsync(new PushSubscription(device.Token, device.P256dh, device.Auth), payload, vapid, ct);
                Interlocked.Increment(ref sent);
            }
            catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
            {
                gone.Add(device);
            }
            catch (Exception ex)
            {
                WebPushFailed(logger, ex, device.Id);
            }
        });

        foreach (var device in gone)
        {
            RemovingExpiredSubscription(logger, device.Id);
            db.Devices.Remove(device);
        }
        // Kept when time ran out too: what was sent and what was found gone still hold.
        await db.SaveChangesAsync(CancellationToken.None);
        if (sent == 0)
        {
            ct.ThrowIfCancellationRequested();
        }
        return sent > 0 || devices.Count == 0 ? SendResult.Ok : new SendResult(false, "No web push subscription accepted the message.");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[web push not configured] To {UserId}: {Title} — {Body}")]
    private static partial void WebPushNotConfigured(ILogger logger, string userId, string title, string body);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removing expired web push subscription {DeviceId}")]
    private static partial void RemovingExpiredSubscription(ILogger logger, Guid deviceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Web push to {DeviceId} failed")]
    private static partial void WebPushFailed(ILogger logger, Exception exception, Guid deviceId);
}

/// <summary>
/// Where the app's own email goes (<c>Email</c>): Azure Communication Services (<c>ConnectionString</c>), or a mail
/// server (<c>Smtp:Host</c> and <c>Smtp:Port</c>), which is how development sends to its local mail catcher. Either
/// needs <c>SenderAddress</c>.
/// </summary>
public sealed class EmailOptions
{
    public string? ConnectionString { get; set; }
    public string? SenderAddress { get; set; }
    public SmtpOptions Smtp { get; set; } = new();

    private bool UsesSmtp => !string.IsNullOrWhiteSpace(Smtp.Host);

    public bool IsConfigured => (UsesSmtp || !string.IsNullOrWhiteSpace(ConnectionString)) && !string.IsNullOrWhiteSpace(SenderAddress);

    /// <summary>
    /// Sends one message: through the mail server when there is one, else Azure Communication Services.
    /// </summary>
    public async Task SendAsync(string to, string subject, string html, string text, CancellationToken ct)
    {
        if (UsesSmtp)
        {
            using var message = new MailMessage(SenderAddress!, to) { Subject = subject, Body = text };
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, null, "text/html"));
            using var smtp = new SmtpClient(Smtp.Host!.Trim(), Smtp.Port);
            await smtp.SendMailAsync(message, ct);
            return;
        }
        await new EmailClient(ConnectionString).SendAsync(WaitUntil.Started, SenderAddress, to, subject, html, text, ct);
    }
}

/// <summary>
/// A mail server that asks for no sign-in: the local mail catcher.
/// </summary>
public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 1025;
}

/// <summary>
/// Email, as <see cref="EmailOptions"/> says where.
/// </summary>
public sealed partial class EmailSender(SocialContext db, IConfiguration configuration, IHostEnvironment environment, ILogger<EmailSender> logger) : IChannelSender
{
    private readonly EmailOptions _options = configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions();

    public DeliveryChannel Channel => DeliveryChannel.Email;

    public bool IsConfigured => _options.IsConfigured;

    public async Task<SendResult> SendAsync(Delivery delivery, CancellationToken ct)
    {
        var item = delivery.InboxItem;
        var email = await db.NotificationPreferences.Where(p => p.UserId == delivery.UserId).Select(p => p.Email).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(email))
        {
            return new SendResult(false, "No email address.");
        }

        if (!_options.IsConfigured)
        {
            // In development the log stands in for the mailbox. Deployed, an address and a message don't belong in
            // logs, and nothing was sent: say so, so the delivery shows as failed instead of quietly "sent".
            if (!environment.IsDevelopment())
            {
                return new SendResult(false, "Email isn't configured (Email:ConnectionString or Email:Smtp:Host, and Email:SenderAddress).");
            }
            EmailNotConfigured(logger, email, item.Title, item.Body);
            return SendResult.Ok;
        }

        var html = $"<p><strong>{WebUtility.HtmlEncode(item.Title)}</strong></p><p>{WebUtility.HtmlEncode(item.Body)}</p>";
        await _options.SendAsync(email, item.Title, html, item.Body, ct);
        return SendResult.Ok;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[email not configured] To {Email}: {Title} — {Body}")]
    private static partial void EmailNotConfigured(ILogger logger, string email, string title, string body);
}
