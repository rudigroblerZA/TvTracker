namespace TvTracker.UI.Models;

/// <param name="Replaces">The device this token takes the place of, when the push service named a new one.</param>
public record RegisterDevice(DevicePlatform Platform, string Token, string? P256dh, string? Auth, Guid? Replaces = null);
