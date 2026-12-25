namespace TvTracker.UI.Models;

public enum NotificationChannel
{
    Phone,
    Browser,
    Email
}

/// <summary>
/// What became of a test notification on one channel, in Social.API's order.
/// </summary>
public enum TestOutcome
{
    Sent,
    Off,
    NoDevice,
    NoAddress,
    NotSetUp,
    Failed
}

public record TestNotification(NotificationChannel Channel, TestOutcome Outcome);
