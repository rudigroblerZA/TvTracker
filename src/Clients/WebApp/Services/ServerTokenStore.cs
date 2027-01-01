using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Distributed;

namespace WebApp.Services;

public record StoredTokens(string AccessToken, string? RefreshToken, string? IdToken, DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Keeps the Keycloak tokens of each sign-in on the server (in Redis), and refreshes the access token when it is about
/// to expire. Tokens never reach the browser. Someone signed in on two browsers has two sets: signing out of one, or a
/// refresh Keycloak refuses there, leaves the other signed in.
/// </summary>
public sealed partial class ServerTokenStore(
    IDistributedCache cache,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<ServerTokenStore> logger)
{
    /// <summary>
    /// The refreshes under way, by the sign-in's key. A page asks for several things at once: they share one, and how it
    /// ends, so that Keycloak in trouble is waited for once and not by each in turn.
    /// </summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> refreshes = new();
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Says which sign-in a cookie is for; made up here, and kept in the cookie with the person's other claims.
    /// </summary>
    internal const string SignInClaim = "tvtracker:sign-in";

    /// <summary>
    /// Keeps the tokens of someone who has just signed in, and marks <paramref name="user"/>, before the cookie is made
    /// of it, as this sign-in's. Nothing is kept for a principal that doesn't say who it is.
    /// </summary>
    public async Task BeginAsync(ClaimsPrincipal user, StoredTokens tokens, CancellationToken ct = default)
    {
        if (user.FindFirst("sub") is { Subject: { } identity })
        {
            identity.AddClaim(new Claim(SignInClaim, Guid.NewGuid().ToString("N")));
            await SaveAsync(Key(user)!, tokens, ct);
        }
    }

    /// <summary>
    /// Signing out: takes this sign-in's tokens off, and returns what they were.
    /// </summary>
    public async Task<StoredTokens?> EndAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (Key(user) is not { } key)
        {
            return null;
        }
        var tokens = await GetAsync(key, ct);
        await cache.RemoveAsync(key, ct);
        return tokens;
    }

    private async Task SaveAsync(string key, StoredTokens tokens, CancellationToken ct)
    {
        await cache.SetStringAsync(key, JsonSerializer.Serialize(tokens), new DistributedCacheEntryOptions
        {
            // Matches the Keycloak SSO session; after that the user signs in again.
            SlidingExpiration = TimeSpan.FromDays(7)
        }, ct);
    }

    private async Task<StoredTokens?> GetAsync(string key, CancellationToken ct)
    {
        var json = await cache.GetStringAsync(key, ct);
        return json is null ? null : JsonSerializer.Deserialize<StoredTokens>(json);
    }

    /// <summary>
    /// Returns a non-expired access token, refreshing it if needed; null when nobody is signed in or the session can't be
    /// renewed. Throws <see cref="HttpRequestException"/> when Keycloak is in trouble and can't say: the sign-in is kept.
    /// </summary>
    public async Task<string?> GetValidAccessTokenAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (Key(user) is not { } key)
        {
            return null;
        }
        var tokens = await GetAsync(key, ct);
        if (tokens is null)
        {
            return null;
        }
        if (tokens.ExpiresAtUtc - RefreshMargin > DateTimeOffset.UtcNow)
        {
            return tokens.AccessToken;
        }

        // Whoever started it may leave, and the others still want it: a caller's leaving ends its own wait alone.
        return await refreshes.GetOrAdd(key, k => new Lazy<Task<string?>>(() => RenewAsync(k))).Value.WaitAsync(ct);
    }

    private async Task<string?> RenewAsync(string key)
    {
        var ct = CancellationToken.None;
        try
        {
            // Read again: the refresh before this one may have just finished.
            var tokens = await GetAsync(key, ct);
            if (tokens is null)
            {
                return null;
            }
            if (tokens.ExpiresAtUtc - RefreshMargin > DateTimeOffset.UtcNow)
            {
                return tokens.AccessToken;
            }

            var refreshed = await RefreshAsync(tokens, ct);
            if (refreshed is null)
            {
                await cache.RemoveAsync(key, ct);
                return null;
            }

            await SaveAsync(key, refreshed, ct);
            return refreshed.AccessToken;
        }
        finally
        {
            refreshes.TryRemove(key, out _);
        }
    }

    private async Task<StoredTokens?> RefreshAsync(StoredTokens tokens, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(tokens.RefreshToken))
        {
            return null;
        }

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokens.RefreshToken,
            ["client_id"] = configuration["Identity:WebClientId"] ?? "tvtracker-web",
            ["client_secret"] = configuration["Identity:WebClientSecret"] ?? ""
        });

        var authority = IdentitySettings.GetAuthority(configuration);
        using var response = await httpClientFactory.CreateClient("keycloak")
            .PostAsync($"{authority}/protocol/openid-connect/token", form, ct);

        if (!response.IsSuccessStatusCode)
        {
            // Only a refusal ends the sign-in, not Keycloak restarting.
            if ((int)response.StatusCode >= 500 || response.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.RequestTimeout)
            {
                throw new HttpRequestException("Keycloak couldn't renew the sign-in.", null, response.StatusCode);
            }
            RefreshFailed(logger, response.StatusCode);
            return null;
        }

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
        if (body?.AccessToken is null)
        {
            return null;
        }

        return new StoredTokens(
            body.AccessToken,
            body.RefreshToken ?? tokens.RefreshToken,
            body.IdToken ?? tokens.IdToken,
            DateTimeOffset.UtcNow.AddSeconds(body.ExpiresIn));
    }

    // A cookie from before each sign-in had tokens of its own goes on with the member's one set, until they sign in again.
    private static string? Key(ClaimsPrincipal user) => user.FindFirst("sub")?.Value is not { } userId ? null
        : user.FindFirst(SignInClaim)?.Value is { } signIn ? $"webapp:tokens:{userId}:{signIn}"
        : $"webapp:tokens:{userId}";

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("id_token")] string? IdToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    [LoggerMessage(Level = LogLevel.Information, Message = "Token refresh failed with {Status}; the user must sign in again")]
    private static partial void RefreshFailed(ILogger logger, System.Net.HttpStatusCode status);
}
