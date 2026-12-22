using TvTracker.UI.Services;

namespace TvTracker.Mobile.Services;

/// <summary>
/// This phone's push registration: the shared <see cref="PushDevice"/> with what only a phone has, the prompt that
/// asks whether the app may show notifications.
/// </summary>
public sealed class PushRegistration(PushDevice device)
{
    public bool IsConfigured => device.IsConfigured;

    /// <summary>
    /// Turning push on from the settings page: asks for the permission, then registers the token.
    /// </summary>
    public async Task<bool> EnableAsync() =>
        await Permissions.RequestAsync<Permissions.PostNotifications>() == PermissionStatus.Granted && await device.EnableAsync();

    /// <inheritdoc cref="PushDevice.ForgetAsync"/>
    public Task ForgetAsync() => device.ForgetAsync();

    /// <inheritdoc cref="PushDevice.RefreshAsync"/>
    public Task RefreshAsync(string? token = null) => device.RefreshAsync(token);
}

/// <summary>
/// What the phone remembers of its push registration, in the app's preferences.
/// </summary>
public sealed class PushPreferences : IPushMemory
{
    public string? Read(string key) => Preferences.Default.Get<string?>(key, null);

    public void Keep(string key, string value) => Preferences.Default.Set(key, value);

    public void Forget(string key) => Preferences.Default.Remove(key);
}
