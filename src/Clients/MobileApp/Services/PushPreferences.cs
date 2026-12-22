using TvTracker.UI.Services;

namespace TvTracker.Mobile.Services;

/// <summary>
/// What the phone remembers of its push registration (<see cref="PushDevice"/>), in the app's preferences.
/// </summary>
public sealed class PushPreferences : IPushMemory
{
    public string? Read(string key) => Preferences.Default.Get<string?>(key, null);

    public void Keep(string key, string value) => Preferences.Default.Set(key, value);

    public void Forget(string key) => Preferences.Default.Remove(key);
}
