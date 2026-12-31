using Microsoft.AspNetCore.Components.Authorization;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// The signed-in user's profile for the current session: timezone for showing air times,
/// region for where-to-watch. Signed-out users get UTC and "US". It follows a sign-in or sign-out made while it lives
/// (the mobile app keeps one for as long as it runs).
/// </summary>
public sealed class UserSession : IDisposable
{
    private readonly IdentityClient identity;
    private readonly AuthenticationStateProvider authState;
    private Task? _loading;
    // Who the profile was loaded for; null when signed out.
    private string? _loadedFor;

    public UserSession(IdentityClient identity, AuthenticationStateProvider authState)
    {
        this.identity = identity;
        this.authState = authState;
        authState.AuthenticationStateChanged += OnAuthenticationChanged;
    }

    public void Dispose() => authState.AuthenticationStateChanged -= OnAuthenticationChanged;

    public Profile? Profile { get; private set; }

    public bool IsSignedIn { get; private set; }

    /// <summary>
    /// Whose session this is; null when signed out, or until it has been asked for (<see cref="EnsureLoadedAsync"/>).
    /// </summary>
    public string? UserId => _loadedFor;

    public TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Utc;

    public string Region => Profile?.Region ?? "US";

    public event Action? Changed;

    public Task EnsureLoadedAsync() => _loading ??= LoadAsync(authState.GetAuthenticationStateAsync());

    /// <summary>
    /// Whether someone is signed in, without waiting for their profile as <see cref="EnsureLoadedAsync"/> does.
    /// </summary>
    public async Task<bool> IsSignedInAsync() => IdOf(await authState.GetAuthenticationStateAsync()) is not null;

    // Nothing loaded yet: the first load reads the state as it then is.
    private void OnAuthenticationChanged(Task<AuthenticationState> state)
    {
        if (_loading is { } loaded)
        {
            _loading = ReloadAsync(loaded, state);
        }
    }

    private async Task ReloadAsync(Task loaded, Task<AuthenticationState> state)
    {
        await loaded;
        // The server raises a change when a circuit starts, with the same person: nothing to load again.
        if (IdOf(await state) != _loadedFor)
        {
            await LoadAsync(state);
            Changed?.Invoke();
        }
    }

    private static string? IdOf(AuthenticationState state) => state.User.Identity is { IsAuthenticated: true } identity
        ? state.User.FindFirst("sub")?.Value ?? identity.Name ?? ""
        : null;

    public void SetProfile(Profile profile)
    {
        Profile = profile;
        TimeZone = TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var tz) ? tz : TimeZoneInfo.Utc;
        Changed?.Invoke();
    }

    public DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, TimeZone);

    public DateTimeOffset Now => ToLocal(DateTimeOffset.UtcNow);

    private void SignedOut()
    {
        _loadedFor = null;
        IsSignedIn = false;
        Profile = null;
        TimeZone = TimeZoneInfo.Utc;
    }

    private async Task LoadAsync(Task<AuthenticationState> state)
    {
        _loadedFor = IdOf(await state);
        if (_loadedFor is null)
        {
            SignedOut();
            return;
        }
        IsSignedIn = true;

        try
        {
            if (await identity.GetProfileAsync() is { } profile)
            {
                SetProfile(profile);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException)
        {
            // Keep defaults; pages show their own errors. But asking may itself have found that the sign-in has ended,
            // and the host then signs them out while this is still the first load (OnAuthenticationChanged).
            if (!await IsSignedInAsync())
            {
                SignedOut();
            }
        }
    }
}
