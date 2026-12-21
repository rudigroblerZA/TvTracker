using Android.App;
using Android.Content;
using AndroidX.Core.App;
using Firebase.Messaging;
using TvTracker.Mobile.Services;

namespace TvTracker.Mobile;

/// <summary>
/// What Firebase tells the app: that the device's token changed, and a message that arrived while the app is open
/// (one that arrives while it is closed Firebase shows itself, and this isn't called).
/// </summary>
[Service(Exported = false)]
[IntentFilter(new[] { "com.google.firebase.MESSAGING_EVENT" })]
public class PushService : FirebaseMessagingService
{
    private const string Channel = "updates";

    public override void OnNewToken(string token)
    {
        base.OnNewToken(token);
        if (IPlatformApplication.Current?.Services.GetService<PushRegistration>() is { } push)
        {
            _ = push.RefreshAsync(token);
        }
    }

    /// <summary>
    /// Shows the message as the notification it would have been with the app closed; tapping it opens the page it
    /// names, through the same <c>link</c> extra.
    /// </summary>
    public override void OnMessageReceived(RemoteMessage message)
    {
        base.OnMessageReceived(message);
        if (message.GetNotification() is not { } said)
        {
            return;
        }
        var notifications = NotificationManagerCompat.From(this);
        if (notifications is null || !notifications.AreNotificationsEnabled() || ApplicationInfo is not { } app)
        {
            return;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            notifications.CreateNotificationChannel(new NotificationChannel(Channel, "Updates", NotificationImportance.Default));
        }

        var open = new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        if (message.Data.TryGetValue("link", out var link))
        {
            open.PutExtra("link", link);
        }
        var id = (message.MessageId ?? link ?? said.Title ?? "").GetHashCode(StringComparison.Ordinal);
        var builder = new NotificationCompat.Builder(this, Channel);
        builder.SetSmallIcon(app.Icon);
        builder.SetContentTitle(said.Title);
        builder.SetContentText(said.Body);
        builder.SetAutoCancel(true);
        builder.SetContentIntent(PendingIntent.GetActivity(this, id, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
        if (builder.Build() is { } notification)
        {
            notifications.Notify(id, notification);
        }
    }
}
