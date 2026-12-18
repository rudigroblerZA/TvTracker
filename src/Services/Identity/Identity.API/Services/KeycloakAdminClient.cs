using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Identity.API.Services;

/// <summary>
/// Calls the Keycloak admin API with the "tvtracker-identity-admin" service account
/// (client credentials; it has the realm-management manage-users role), or, for setting client secrets
/// (<see cref="RealmSecretsSeeder"/>), with a master-realm admin token from <see cref="GetMasterAdminTokenAsync"/>.
/// </summary>
public sealed partial class KeycloakAdminClient(HttpClient httpClient, IConfiguration configuration, ILogger<KeycloakAdminClient> logger)
{
    private string BaseUrl => (configuration["Identity:Url"] ?? throw new InvalidOperationException("Missing Identity:Url")).TrimEnd('/');

    private string RealmUrl => $"{BaseUrl}/admin/realms/{IdentitySettings.Realm}";

    private string Users => $"{RealmUrl}/users";

    private async Task<JsonObject?> GetRealmAsync(string token, CancellationToken cancellationToken) =>
        (await SendAsync<JsonObject>(HttpMethod.Get, RealmUrl, token, null, cancellationToken)).Body;

    public async Task DeleteUserAsync(string userId, CancellationToken cancellationToken)
    {
        var token = await GetAdminTokenAsync(cancellationToken);
        var (status, _) = await SendAsync<JsonNode>(HttpMethod.Delete, $"{Users}/{Uri.EscapeDataString(userId)}", token, null, cancellationToken,
            HttpStatusCode.NotFound);
        if (status == HttpStatusCode.NotFound)
        {
            UserAlreadyDeleted(logger, userId);
        }
    }

    /// <summary>
    /// Whether Keycloak has a user with this id.
    /// </summary>
    public async Task<bool> UserExistsAsync(string userId, CancellationToken cancellationToken)
    {
        var token = await GetAdminTokenAsync(cancellationToken);
        var (status, _) = await SendAsync<JsonObject>(HttpMethod.Get, $"{Users}/{Uri.EscapeDataString(userId)}", token, null, cancellationToken,
            HttpStatusCode.NotFound);
        return status != HttpStatusCode.NotFound;
    }

    /// <summary>
    /// Makes sure a user exists with this password: creates them when missing (true), else resets their password, so
    /// the configured value is the one that holds (false).
    /// </summary>
    public async Task<bool> EnsureUserAsync(string username, string password, string email, string firstName, string lastName,
        CancellationToken cancellationToken)
    {
        var token = await GetAdminTokenAsync(cancellationToken);
        if (await FindUserIdAsync(token, username, cancellationToken) is { } id)
        {
            await ResetPasswordAsync(token, id, password, cancellationToken);
            return false;
        }

        var (status, _) = await SendAsync<JsonNode>(HttpMethod.Post, Users, token, new JsonObject
        {
            ["username"] = username,
            ["email"] = email,
            ["firstName"] = firstName,
            ["lastName"] = lastName,
            ["enabled"] = true,
            ["emailVerified"] = true,
            ["credentials"] = new JsonArray(new JsonObject { ["type"] = "password", ["value"] = password, ["temporary"] = false })
        }, cancellationToken, HttpStatusCode.Conflict);
        if (status != HttpStatusCode.Conflict)
        {
            return true;
        }
        // Created between the lookup and the create (the realm import finishing): still give it this password.
        if (await FindUserIdAsync(token, username, cancellationToken) is { } created)
        {
            await ResetPasswordAsync(token, created, password, cancellationToken);
        }
        return false;
    }

    private async Task ResetPasswordAsync(string token, string userId, string password, CancellationToken cancellationToken) =>
        await SendAsync<JsonNode>(HttpMethod.Put, $"{Users}/{userId}/reset-password", token,
            new JsonObject { ["type"] = "password", ["value"] = password, ["temporary"] = false }, cancellationToken);

    /// <summary>
    /// A token for the master realm's admin (password grant through admin-cli), which can manage clients.
    /// </summary>
    public Task<string> GetMasterAdminTokenAsync(string username, string password, CancellationToken cancellationToken) =>
        RequestTokenAsync("master", new() { ["grant_type"] = "password", ["client_id"] = "admin-cli", ["username"] = username, ["password"] = password },
            cancellationToken);

    /// <summary>
    /// The same, for the admin in configuration (<c>Keycloak:AdminUsername</c> / <c>AdminPassword</c>); null when
    /// this service wasn't given one.
    /// </summary>
    public async Task<string?> GetMasterAdminTokenAsync(CancellationToken cancellationToken) =>
        configuration["Keycloak:AdminUsername"] is { Length: > 0 } username && configuration["Keycloak:AdminPassword"] is { Length: > 0 } password
            ? await GetMasterAdminTokenAsync(username, password, cancellationToken)
            : null;

    /// <summary>
    /// Sets a confidential client's secret unless it already is that. Null when the realm has no such client, else whether
    /// it changed.
    /// </summary>
    public async Task<bool?> SetClientSecretAsync(string token, string clientId, string secret, CancellationToken cancellationToken)
    {
        if (await FindClientAsync(token, clientId, cancellationToken) is not var (client, id))
        {
            return null;
        }
        var (_, current) = await SendAsync<JsonObject>(HttpMethod.Get, $"{Clients}/{id}/client-secret", token, null, cancellationToken);
        if (current?["value"]?.GetValue<string>() == secret)
        {
            return false;
        }
        client["secret"] = secret;
        await SendAsync<JsonNode>(HttpMethod.Put, $"{Clients}/{id}", token, client, cancellationToken);
        return true;
    }

    /// <summary>
    /// Creates a service client (<see cref="TvTracker.ServiceClients.Definition"/>) unless the realm has it. True when it
    /// created it.
    /// </summary>
    public async Task<bool> EnsureServiceClientAsync(string token, string clientId, string name, string secret, CancellationToken cancellationToken)
    {
        if (await FindClientAsync(token, clientId, cancellationToken) is not null)
        {
            return false;
        }
        var (status, _) = await SendAsync<JsonNode>(HttpMethod.Post, Clients, token,
            System.Text.Json.JsonSerializer.SerializeToNode(TvTracker.ServiceClients.Definition(clientId, name, secret)), cancellationToken,
            HttpStatusCode.Conflict);
        return status != HttpStatusCode.Conflict;
    }

    /// <summary>
    /// Makes the realm require HTTPS from outside addresses and lock an account for a while after repeated wrong
    /// passwords; false when it already does. The realm file (made for development) has neither.
    /// </summary>
    public async Task<bool> HardenRealmAsync(string token, CancellationToken cancellationToken)
    {
        var realm = await GetRealmAsync(token, cancellationToken);
        if (realm is null || (realm["sslRequired"]?.GetValue<string>() == "external" && realm["bruteForceProtected"]?.GetValue<bool>() == true))
        {
            return false;
        }
        await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, token, new JsonObject { ["sslRequired"] = "external", ["bruteForceProtected"] = true },
            cancellationToken);
        return true;
    }

    /// <summary>
    /// The realm's name, which Keycloak's sign-in pages and its mail show as the app's, kept in step with the app's
    /// name (white label): the one an admin set in Settings, else the one the app was started with. The realm file
    /// carries the default name, and is imported once. False when the realm already has the name, or there is no
    /// master admin to set it with.
    /// </summary>
    public async Task<bool> RenameRealmAsync(string? nameInSettings, CancellationToken cancellationToken)
    {
        if (await GetMasterAdminTokenAsync(cancellationToken) is not { } token)
        {
            return false;
        }
        var name = MailAccount.AppName(configuration, nameInSettings);
        var realm = await GetRealmAsync(token, cancellationToken);
        if (realm is null || realm["displayName"]?.GetValue<string>() == name)
        {
            return false;
        }
        await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, token, new JsonObject { ["displayName"] = name }, cancellationToken);
        return true;
    }

    /// <summary>
    /// Makes the realm's sign-in pages use <paramref name="theme"/> (a folder the AppHost mounts into Keycloak); false
    /// when they already do. The realm file names it, but a realm imported before the theme existed keeps Keycloak's own.
    /// </summary>
    public async Task<bool> SetLoginThemeAsync(string token, string theme, CancellationToken cancellationToken)
    {
        var realm = await GetRealmAsync(token, cancellationToken);
        if (realm is null || realm["loginTheme"]?.GetValue<string>() == theme)
        {
            return false;
        }
        await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, token, new JsonObject { ["loginTheme"] = theme }, cancellationToken);
        return true;
    }

    /// <summary>
    /// The realm attribute saying the mail account is the one the app set.
    /// </summary>
    private const string MailMark = "tvtracker.mailAccount";

    /// <summary>
    /// Lets people sign up and sign in with an outside account (<paramref name="alias"/> is Keycloak's name for the
    /// provider, such as "google"): creates the realm's identity provider with the app's client id and secret there,
    /// or brings an existing one up to date. Returns what it did, for the log.
    /// <list type="bullet">
    /// <item><b>The address is trusted:</b> the provider has confirmed it, so the account starts with a verified
    /// email.</item>
    /// <item><b>Always written when it exists:</b> Keycloak never gives a stored secret back, so there's nothing to
    /// compare a new one with.</item>
    /// </list>
    /// </summary>
    public async Task<string> EnsureIdentityProviderAsync(string token, string alias, string clientId, string clientSecret,
        CancellationToken cancellationToken)
    {
        var providers = $"{BaseUrl}/admin/realms/{IdentitySettings.Realm}/identity-provider/instances";
        var provider = new JsonObject
        {
            ["alias"] = alias,
            ["providerId"] = alias,
            ["enabled"] = true,
            ["trustEmail"] = true,
            ["config"] = new JsonObject
            {
                ["clientId"] = clientId,
                ["clientSecret"] = clientSecret,
                ["defaultScope"] = "openid profile email",
                // Name and address are taken when the account is made, and are the person's to change after.
                ["syncMode"] = "IMPORT"
            }
        };
        var (status, existing) = await SendAsync<JsonObject>(HttpMethod.Get, $"{providers}/{alias}", token, null, cancellationToken,
            HttpStatusCode.NotFound);
        if (status == HttpStatusCode.NotFound)
        {
            await SendAsync<JsonNode>(HttpMethod.Post, providers, token, provider, cancellationToken);
            return "added";
        }
        // Keeps what an admin set by hand in Keycloak's console (mappers aside, which live elsewhere).
        if (existing?["internalId"]?.GetValue<string>() is { } internalId)
        {
            provider["internalId"] = internalId;
        }
        await SendAsync<JsonNode>(HttpMethod.Put, $"{providers}/{alias}", token, provider, cancellationToken);
        return existing?["config"]?["clientId"]?.GetValue<string>() == clientId && existing["enabled"]?.GetValue<bool>() == true
            ? "kept"
            : "updated";
    }

    /// <summary>
    /// Adds <paramref name="pattern"/> to a client's allowed redirect and post-logout redirect addresses unless it's
    /// there. Null when the realm has no such client, else whether it changed.
    /// </summary>
    public async Task<bool?> AllowRedirectAsync(string token, string clientId, string pattern, CancellationToken cancellationToken)
    {
        if (await FindClientAsync(token, clientId, cancellationToken) is not var (client, id))
        {
            return null;
        }
        var redirects = client["redirectUris"] as JsonArray ?? [];
        var attributes = client["attributes"] as JsonObject ?? [];
        // Keycloak keeps post-logout addresses as one attribute, separated by "##".
        var logouts = (attributes["post.logout.redirect.uris"]?.GetValue<string>() ?? "").Split("##", StringSplitOptions.RemoveEmptyEntries).ToList();
        var known = redirects.Any(r => r?.GetValue<string>() == pattern);
        if (known && logouts.Contains(pattern))
        {
            return false;
        }
        if (!known)
        {
            redirects.Add(pattern);
        }
        if (!logouts.Contains(pattern))
        {
            logouts.Add(pattern);
        }
        client["redirectUris"] = redirects.DeepClone();
        attributes["post.logout.redirect.uris"] = string.Join("##", logouts);
        client["attributes"] = attributes.DeepClone();
        await SendAsync<JsonNode>(HttpMethod.Put, $"{Clients}/{id}", token, client, cancellationToken);
        return true;
    }

    private string Clients => $"{BaseUrl}/admin/realms/{IdentitySettings.Realm}/clients";

    private async Task<(JsonObject Client, string Id)?> FindClientAsync(string token, string clientId, CancellationToken cancellationToken)
    {
        var (_, found) = await SendAsync<JsonArray>(HttpMethod.Get, $"{Clients}?clientId={Uri.EscapeDataString(clientId)}", token, null, cancellationToken);
        return found?.FirstOrDefault() is JsonObject client && client["id"]?.GetValue<string>() is { } id ? (client, id) : null;
    }

    private async Task<string?> FindUserIdAsync(string token, string username, CancellationToken cancellationToken)
    {
        var (_, found) = await SendAsync<JsonArray>(HttpMethod.Get, $"{Users}?username={Uri.EscapeDataString(username)}&exact=true", token, null,
            cancellationToken);
        return found?.FirstOrDefault()?["id"]?.GetValue<string>();
    }

    /// <summary>
    /// One admin API call with a bearer token: fails unless it succeeds or answers one of <paramref name="tolerated"/>; a
    /// successful GET's JSON body comes back.
    /// </summary>
    private async Task<(HttpStatusCode Status, T? Body)> SendAsync<T>(HttpMethod method, string url, string token, JsonNode? body,
        CancellationToken cancellationToken, params HttpStatusCode[] tolerated) where T : JsonNode
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (tolerated.Contains(response.StatusCode))
        {
            return (response.StatusCode, null);
        }
        response.EnsureSuccessStatusCode();
        return (response.StatusCode, method == HttpMethod.Get ? await response.Content.ReadFromJsonAsync<T>(cancellationToken) : null);
    }

    private Task<string> GetAdminTokenAsync(CancellationToken cancellationToken) =>
        RequestTokenAsync(IdentitySettings.Realm, new()
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = configuration["Identity:AdminClientId"] ?? "tvtracker-identity-admin",
            ["client_secret"] = configuration["Identity:AdminClientSecret"] ?? throw new InvalidOperationException("Missing Identity:AdminClientSecret")
        }, cancellationToken);

    private async Task<string> RequestTokenAsync(string realm, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsync($"{BaseUrl}/realms/{realm}/protocol/openid-connect/token",
            new FormUrlEncodedContent(form), cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken))?.AccessToken
            ?? throw new InvalidOperationException("Keycloak returned no access token.");
    }

    private sealed record TokenResponse([property: JsonPropertyName("access_token")] string AccessToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Keycloak user {UserId} was already deleted")]
    private static partial void UserAlreadyDeleted(ILogger logger, string userId);
}
