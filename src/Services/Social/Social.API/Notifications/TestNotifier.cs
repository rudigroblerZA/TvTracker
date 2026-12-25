using Social.Data;
using TvTracker;

namespace Social.API.Notifications;

/// <summary>
/// What became of a test on one channel. The UI has the same list in the same order: a new one goes last.
/// </summary>
public enum TestOutcome
{
    /// <summary>The service that delivers it took it. Whether it arrives is theirs, and the member's to see.</summary>
    Sent,

    /// <summary>The member has the channel off.</summary>
    Off,

    /// <summary>No phone, or no browser, of the member's has push on.</summary>
    NoDevice,
    NoAddress,

    /// <summary>This deployment has nothing to send with on the channel.</summary>
    NotSetUp,
    Failed
}

public record TestResultDto(DeliveryChannel Channel, TestOutcome Outcome);

/// <summary>
/// A test notification a member asks for in Settings: sent at once by the same senders as an alert, each way alerts go
/// out, and told how each went. It leaves nothing in the inbox or the queue, and quiet hours don't hold it, since the
/// member is there waiting for it.
/// </summary>
public sealed partial class TestNotifier(IServiceScopeFactory scopes, Branding brand, TimeProvider time, ILogger<TestNotifier> logger)
{
    /// <summary>
    /// How long a channel has. The web app asks again when an answer takes ten seconds, and a member would be sent the
    /// test twice.
    /// </summary>
    internal TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(8);

    public async Task<TestResultDto[]> SendAsync(NotificationPreferences prefs, IReadOnlyCollection<DevicePlatform> devices, CancellationToken ct) =>
        await Task.WhenAll(
            ResultAsync(DeliveryChannel.Push, prefs, prefs.PushEnabled,
                devices.Any(p => p != DevicePlatform.Web) ? null : TestOutcome.NoDevice, ct),
            ResultAsync(DeliveryChannel.WebPush, prefs, prefs.WebPushEnabled,
                devices.Contains(DevicePlatform.Web) ? null : TestOutcome.NoDevice, ct),
            // The weekly digest is email too, whether or not alerts are.
            ResultAsync(DeliveryChannel.Email, prefs, prefs.EmailEnabled || prefs.WeeklyDigest,
                string.IsNullOrWhiteSpace(prefs.Email) ? TestOutcome.NoAddress : null, ct));

    private async Task<TestResultDto> ResultAsync(DeliveryChannel channel, NotificationPreferences prefs, bool on, TestOutcome? nowhere, CancellationToken ct) =>
        new(channel, on ? await SendAsync(channel, prefs, nowhere, ct) : TestOutcome.Off);

    private async Task<TestOutcome> SendAsync(DeliveryChannel channel, NotificationPreferences prefs, TestOutcome? nowhere, CancellationToken ct)
    {
        // The channels are sent at the same time, so each has senders and a database context of its own.
        await using var scope = scopes.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetServices<IChannelSender>().Single(s => s.Channel == channel);
        if (!sender.IsConfigured)
        {
            return TestOutcome.NotSetUp;
        }
        if (nowhere is { } reason)
        {
            return reason;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var item = new InboxItem
        {
            Id = Guid.CreateVersion7(),
            UserId = prefs.UserId,
            Title = "Test notification",
            Body = $"Notifications from {brand.AppName} reach you here.",
            Link = "/settings",
            CreatedAtUtc = now
        };
        var delivery = NotificationFanOut.NewDelivery(item, channel, now);
        delivery.InboxItem = item;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try
        {
            var result = await sender.SendAsync(delivery, limit.Token);
            if (result.Success)
            {
                return TestOutcome.Sent;
            }
            Refused(logger, channel, result.Error);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // What went wrong is the operator's to read; the member is told that it did.
            NotSent(logger, ex, channel);
        }
        return TestOutcome.Failed;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A test notification by {Channel} wasn't sent: {Error}")]
    private static partial void Refused(ILogger logger, DeliveryChannel channel, string? error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A test notification by {Channel} failed")]
    private static partial void NotSent(ILogger logger, Exception exception, DeliveryChannel channel);
}
