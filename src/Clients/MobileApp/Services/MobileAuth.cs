using System.Security.Claims;
using System.Text;
using System.Text.Json;
using IdentityModel.Client;
using IdentityModel.OidcClient;
using IdentityModel.OidcClient.Browser;
using IdentityModel.OidcClient.Results;
using Microsoft.AspNetCore.Components.Authorization;
using TvTracker.UI.Services;
// MAUI's implicit usings bring in Microsoft.Maui.ApplicationModel.IBrowser (the system browser, with OpenAsync),
// which takes the plain name; the OIDC client needs its own browser interface.
using OidcBrowser = IdentityModel.OidcClient.Browser.IBrowser;

namespace TvTracker.Mobile.Services;

/// <summary>
/// Opens the sign-in page in the system browser and returns the redirect (<see cref="MobileSettings.RedirectUri"/>).
/// On Windows the page opens inside the app instead (MAUI's web authenticator doesn't work there), and on a TV too,
/// which may have no browser to open.
/// </summary>
public sealed class MauiAuthBrowser : OidcBrowser
{
    public const string CancelledError = "Sign-in was cancelled.";

    public static BrowserResult Cancelled() => new() { ResultType = BrowserResultType.UserCancel, Error = CancelledError };

    public async Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        try
        {
            if (DeviceInfo.Platform == DevicePlatform.WinUI || MobilePlatformServices.IsTv)
            {
                return await SignInPage.ShowAsync(options);
            }

            var result = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions
            {
                Url = new Uri(options.StartUrl),
                CallbackUrl = new Uri(options.EndUrl)
            });

            var query = string.Join("&", result.Properties.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
            return new BrowserResult { ResultType = BrowserResultType.Success, Response = $"{options.EndUrl}?{query}" };
        }
        catch (TaskCanceledException)
        {
            return Cancelled();
        }
        catch (Exception ex)
        {
            // Thrown into the click that started it, this would stop the whole page answering.
            return new BrowserResult { ResultType = BrowserResultType.UnknownError, Error = ex.Message };
        }
    }
}

/// <summary>
/// The sign-in page shown over the app, closed when it redirects back (tvtracker://callback?...) or is cancelled.
/// </summary>
internal sealed class SignInPage : ContentPage
{
    private readonly TaskCompletionSource<BrowserResult> _done = new();
    private readonly string _endUrl;

    private SignInPage(BrowserOptions options)
    {
        _endUrl = options.EndUrl;

        var cancel = new Button { Text = "Cancel", HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(8) };
        cancel.Clicked += (_, _) => Cancelled();

        var web = new WebView { Source = options.StartUrl };
        web.Navigating += OnNavigating;

        var grid = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        grid.Add(cancel, 0, 0);
        grid.Add(web, 0, 1);
        Content = grid;
    }

    public static Task<BrowserResult> ShowAsync(BrowserOptions options) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var host = MobilePlatformServices.CurrentPage
            ?? throw new InvalidOperationException("There is no window to show the sign-in page in.");

        var page = new SignInPage(options);
        await host.Navigation.PushModalAsync(page);
        try
        {
            return await page._done.Task;
        }
        finally
        {
            if (host.Navigation.ModalStack.Contains(page))
            {
                await host.Navigation.PopModalAsync();
            }
        }
    });

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Cancelled();
    }

    private void OnNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (!e.Url.StartsWith(_endUrl, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // The redirect is the answer, not a page to load.
        e.Cancel = true;
        _done.TrySetResult(new BrowserResult { ResultType = BrowserResultType.Success, Response = e.Url });
    }

    private void Cancelled() =>
        _done.TrySetResult(MauiAuthBrowser.Cancelled());
}

public record MobileTokens(string AccessToken, string? RefreshToken, string? IdToken, DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Keycloak sign-in for the mobile app: authorization code + PKCE in the system browser,
/// tokens in secure storage, refresh on demand.
/// </summary>
public sealed class MobileAuthService(IHttpClientFactory http, ConnectionState connection)
{
    private const string StorageKey = "tvtracker.tokens";
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(60);

    private readonly OidcClient _client = new(new OidcClientOptions
    {
        Authority = MobileSettings.Authority,
        ClientId = MobileSettings.ClientId,
        Scope = "openid profile email offline_access",
        // RedirectUri and PostLogoutRedirectUri are set as each is used (Client).
        Browser = new MauiAuthBrowser(),
        // Local Keycloak runs on plain http; a deployment's never does.
        Policy = new Policy { Discovery = new DiscoveryPolicy { RequireHttps = MobileSettings.TalksToDeployment } }
    });

    /// <summary>
    /// The client, sending people back to the address that is right now: a phone may have verified the site since.
    /// </summary>
    private OidcClient Client()
    {
        _client.Options.RedirectUri = _client.Options.PostLogoutRedirectUri = MobileSettings.RedirectUri;
        return _client;
    }

    private readonly SharedRenewal<string?> _renewal = new(TimeProvider.System);

    /// <summary>Held only while the tokens are read or written, never over the network.</summary>
    private readonly SemaphoreSlim _storing = new(1, 1);
    private MobileTokens? _tokens;
    private bool _loaded;

    public event Action? SignedInChanged;

    /// <summary>
    /// Runs as a sign-out begins, while calls can still be made as the member (taking this device off their account).
    /// Signing out waits for it, so it keeps itself short (<see cref="PushDevice.SignOutLimit"/>).
    /// </summary>
    public Func<Task>? SigningOut { get; set; }

    /// <summary>
    /// Null when signed in or when the member cancelled; otherwise why sign-in failed.
    /// </summary>
    public async Task<string?> SignInAsync()
    {
        LoginResult result;
        try
        {
            result = await Client().LoginAsync(new LoginRequest());
        }
        catch (Exception ex)
        {
            // The sign-in server can't be reached, say: the client throws rather than answer.
            return ex.Message;
        }

        if (result.IsError)
        {
            return result.Error is MauiAuthBrowser.CancelledError or "UserCancel" ? null : result.ErrorDescription ?? result.Error;
        }

        await SaveAsync(new MobileTokens(result.AccessToken, result.RefreshToken, result.IdentityToken, result.AccessTokenExpiration));
        connection.ClearSessionEnded();
        SignedInChanged?.Invoke();
        return null;
    }

    public async Task SignOutAsync()
    {
        if (SigningOut is { } leaving)
        {
            await leaving();
        }
        var tokens = await LoadAsync();
        var idToken = tokens?.IdToken;
        if (tokens?.RefreshToken is { } refreshToken)
        {
            // The refresh token is an offline one, which ending the browser's session below leaves valid: give it up
            // at Keycloak first. Best effort and short, so signing out works without a connection.
            using var client = http.CreateClient();
            await RefreshTokenRevocation.RevokeAsync(client, MobileSettings.Authority, MobileSettings.ClientId, refreshToken,
                RefreshTokenRevocation.SignOutLimit);
        }
        await SaveAsync(null);
        connection.ClearSessionEnded();
        SignedInChanged?.Invoke();

        try
        {
            await Client().LogoutAsync(new LogoutRequest { IdTokenHint = idToken });
        }
        catch (Exception)
        {
            // Local sign-out already happened; ending the Keycloak session is best effort.
        }
    }

    /// <summary>
    /// A token that is still good, renewed when it is about to run out; null when nobody is signed in or the renewal was
    /// refused, which ends the sign-in. Throws <see cref="HttpRequestException"/> when it has run out and the sign-in
    /// server can't say (<see cref="SignInRenewal"/>): the caller then does as it does without a connection.
    /// </summary>
    public async Task<string?> GetAccessTokenAsync()
    {
        var tokens = await LoadAsync();
        if (tokens is null)
        {
            return null;
        }
        if (tokens.ExpiresAtUtc - RefreshMargin > DateTimeOffset.UtcNow)
        {
            return tokens.AccessToken;
        }
        if (tokens.RefreshToken is null)
        {
            return null;
        }
        try
        {
            return await _renewal.RunAsync(RenewAsync);
        }
        catch (HttpRequestException ex)
        {
            return StillGood(tokens, ex.Message);
        }
    }

    /// <summary>
    /// The new access token; null when the renewal was refused or the member signed out meanwhile. One at a time
    /// (<see cref="SharedRenewal{T}"/>).
    /// </summary>
    private async Task<string?> RenewAsync()
    {
        // Read again: the renewal before this one may have just finished.
        var tokens = await LoadAsync();
        if (tokens?.RefreshToken is null)
        {
            return null;
        }
        if (tokens.ExpiresAtUtc - RefreshMargin > DateTimeOffset.UtcNow)
        {
            return tokens.AccessToken;
        }

        RefreshTokenResult refreshed;
        try
        {
            refreshed = await _client.RefreshTokenAsync(tokens.RefreshToken);
        }
        catch (Exception ex)
        {
            // The client throws, rather than answer, when it can't read the server's settings first (the app was
            // opened while the server is down).
            throw new HttpRequestException(ex.Message, ex);
        }
        if (SignInRenewal.IsRefused(refreshed.Error))
        {
            if (await ReplaceAsync(tokens, null))
            {
                connection.ReportSessionEnded();
                SignedInChanged?.Invoke();
            }
            return null;
        }
        if (refreshed.IsError)
        {
            throw new HttpRequestException(refreshed.Error);
        }

        var updated = new MobileTokens(refreshed.AccessToken, refreshed.RefreshToken ?? tokens.RefreshToken,
            refreshed.IdentityToken ?? tokens.IdToken, refreshed.AccessTokenExpiration);
        // Not when signed out meanwhile (signing out doesn't wait for this): it would sign them in again.
        return await ReplaceAsync(tokens, updated) ? updated.AccessToken : null;
    }

    /// <summary>
    /// The token there is, while it lasts: it is renewed a little early.
    /// </summary>
    private static string StillGood(MobileTokens tokens, string why) => tokens.ExpiresAtUtc > DateTimeOffset.UtcNow
        ? tokens.AccessToken
        : throw new HttpRequestException($"The sign-in couldn't be renewed: {why}");

    /// <summary>
    /// The signed-in user from the stored id token (no network call).
    /// </summary>
    public async Task<ClaimsPrincipal> GetUserAsync()
    {
        var tokens = await LoadAsync();
        if (tokens?.IdToken is null)
        {
            return new ClaimsPrincipal(new ClaimsIdentity());
        }

        var claims = ReadJwtClaims(tokens.IdToken);
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "keycloak", "name", "role"));
    }

    private async Task<MobileTokens?> LoadAsync()
    {
        await _storing.WaitAsync();
        try
        {
            if (!_loaded)
            {
                var json = await SecureStorage.Default.GetAsync(StorageKey);
                _tokens = json is null ? null : JsonSerializer.Deserialize<MobileTokens>(json);
                _loaded = true;
            }
            return _tokens;
        }
        finally
        {
            _storing.Release();
        }
    }

    /// <summary>
    /// Signing in and out: whatever was there is replaced.
    /// </summary>
    private async Task SaveAsync(MobileTokens? tokens)
    {
        await _storing.WaitAsync();
        try
        {
            await WriteAsync(tokens);
        }
        finally
        {
            _storing.Release();
        }
    }

    /// <summary>
    /// Replaces <paramref name="expected"/>, or does nothing and answers false when others have taken its place.
    /// </summary>
    private async Task<bool> ReplaceAsync(MobileTokens expected, MobileTokens? next)
    {
        await _storing.WaitAsync();
        try
        {
            if (!ReferenceEquals(_tokens, expected))
            {
                return false;
            }
            await WriteAsync(next);
            return true;
        }
        finally
        {
            _storing.Release();
        }
    }

    private async Task WriteAsync(MobileTokens? tokens)
    {
        _tokens = tokens;
        _loaded = true;
        if (tokens is null)
        {
            SecureStorage.Default.Remove(StorageKey);
        }
        else
        {
            await SecureStorage.Default.SetAsync(StorageKey, JsonSerializer.Serialize(tokens));
        }
    }

    private static List<Claim> ReadJwtClaims(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2)
        {
            return [];
        }

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');

        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        var claims = new List<Claim>();
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                claims.AddRange(property.Value.EnumerateArray().Select(v => new Claim(property.Name, v.ToString())));
            }
            else
            {
                claims.Add(new Claim(property.Name, property.Value.ToString()));
            }
        }
        return claims;
    }
}

public sealed class MobileAuthStateProvider : AuthenticationStateProvider, IDisposable
{
    private readonly MobileAuthService _auth;

    public MobileAuthStateProvider(MobileAuthService auth)
    {
        _auth = auth;
        _auth.SignedInChanged += OnChanged;
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync() => new(await _auth.GetUserAsync());

    private void OnChanged() => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());

    public void Dispose() => _auth.SignedInChanged -= OnChanged;
}

public sealed class MobileAccessTokenProvider(MobileAuthService auth) : IAccessTokenProvider
{
    public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        // Only the waiting stops: a renewal under way still finishes, and its new refresh token is kept.
        auth.GetAccessTokenAsync().WaitAsync(cancellationToken);
}

public sealed class MobileAuthActions(MobileAuthService auth) : IAuthActions
{
    public async Task SignInAsync(string? returnUrl = null)
    {
        var problem = await auth.SignInAsync();
        if (problem is not null && MobilePlatformServices.CurrentPage is { } page)
        {
            await page.DisplayAlertAsync("Couldn't sign in", problem, "OK");
        }
    }

    public Task SignOutAsync() => auth.SignOutAsync();
}
