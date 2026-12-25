namespace TvTracker.UI.Models;

/// <param name="Replaces">The device this token takes the place of, when the push service named a new one.</param>
/// <param name="TurnOn">The member has just asked for alerts here: the way they are sent to it is turned on too.</param>
public record RegisterDevice(DevicePlatform Platform, string Token, string? P256dh, string? Auth, Guid? Replaces = null, bool TurnOn = false);
