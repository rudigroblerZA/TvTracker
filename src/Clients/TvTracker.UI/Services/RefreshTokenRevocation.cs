namespace TvTracker.UI.Services;

/// <summary>
/// Giving a refresh token up at the sign-in server as the phone app signs out (RFC 7009, Keycloak's
/// <c>protocol/openid-connect/revoke</c>). The app asks for <c>offline_access</c>, and ending the browser's session
/// doesn't end an offline token: without this, a copy of it would go on getting access tokens after the member signed out.
/// </summary>
public static class RefreshTokenRevocation
{
    /// <summary>
    /// How long signing out waits for the sign-in server, as it does for the push token (<see cref="PushDevice.SignOutLimit"/>).
    /// </summary>
    public static readonly TimeSpan SignOutLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The realm's revocation endpoint, <paramref name="authority"/> being the realm's address
    /// (<c>https://HOST/realms/tvtracker</c>).
    /// </summary>
    public static Uri Endpoint(string authority) => new($"{authority.TrimEnd('/')}/protocol/openid-connect/revoke");

    /// <summary>
    /// Asks the sign-in server to revoke <paramref name="refreshToken"/> for the public client
    /// <paramref name="clientId"/>. Best effort: false, and never an exception, when the server couldn't be reached
    /// within <paramref name="limit"/> or refused, so signing out works without a connection.
    /// </summary>
    public static async Task<bool> RevokeAsync(HttpClient http, string authority, string clientId, string refreshToken, TimeSpan limit)
    {
        using var stop = new CancellationTokenSource(limit);
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["token"] = refreshToken,
                ["token_type_hint"] = "refresh_token"
            });
            using var response = await http.PostAsync(Endpoint(authority), form, stop.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
