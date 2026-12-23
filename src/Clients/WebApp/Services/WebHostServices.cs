using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using TvTracker.UI.Services;

namespace WebApp.Services;

/// <summary>
/// Reads the signed-in user's access token from the server-side token store.
/// </summary>
public sealed class WebAccessTokenProvider(AuthenticationStateProvider authState, ServerTokenStore tokens) : IAccessTokenProvider
{
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        var state = await authState.GetAuthenticationStateAsync();
        var userId = state.User.FindFirst("sub")?.Value;
        return userId is null ? null : await tokens.GetValidAccessTokenAsync(userId, cancellationToken);
    }
}

/// <summary>
/// Sign-in and sign-out are full-page redirects through the account endpoints (see Program.cs). Signing out first ends
/// this browser's push, which is the member's.
/// </summary>
public sealed class WebAuthActions(NavigationManager navigation, BrowserPush push) : IAuthActions
{
    public Task SignInAsync(string? returnUrl = null)
    {
        var target = navigation.ToBaseRelativePath(returnUrl ?? navigation.Uri);
        navigation.NavigateTo($"account/login?returnUrl={Uri.EscapeDataString("/" + target)}", forceLoad: true);
        return Task.CompletedTask;
    }

    public async Task SignOutAsync()
    {
        await push.ForgetAsync();
        navigation.NavigateTo("account/logout", forceLoad: true);
    }
}

/// <summary>
/// Browser features through wwwroot/js/tvtracker.js.
/// </summary>
public sealed class WebPlatformServices(IJSRuntime js, BrowserPush push, NavigationManager navigation) : IPlatformServices
{
    public Task<PushStatus> GetPushStatusAsync() => push.GetStatusAsync();

    public bool BottomBarWhenNarrow => true;

    public string PublicWebAddress => navigation.BaseUri;

    public async Task<bool> ShareLinkAsync(string title, string url) => await js.InvokeAsync<bool>("tvtracker.shareLink", title, url);

    public async Task<string?> GetDeviceTimeZoneAsync() => await js.InvokeAsync<string?>("tvtracker.timeZone");

    public Task<bool> EnablePushAsync() => push.EnableAsync();

    public async Task SaveTextFileAsync(string fileName, string content) =>
        await js.InvokeVoidAsync("tvtracker.downloadText", fileName, content);

    public async Task<string?> GetPreferenceAsync(string key) => await js.InvokeAsync<string?>("tvtracker.getPreference", key);

    public async Task SetPreferenceAsync(string key, string? value) => await js.InvokeVoidAsync("tvtracker.setPreference", key, value);
}
