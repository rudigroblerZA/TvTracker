using Identity.Data;
using Microsoft.EntityFrameworkCore;

namespace Identity.API.Services;

/// <summary>
/// Puts the AppHost's client secrets (<c>Keycloak:ClientSecrets:{clientId}</c>) into Keycloak's realm on every start. The
/// app admin's password is <see cref="AdminAccountSeeder"/>'s, which resets it each start.
/// <list type="bullet">
/// <item><b>Why:</b> the realm file carries the development values and Keycloak imports it only on its first start, so a
/// deployment's realm would otherwise keep secrets anyone can read in the repository. With this, the AppHost's secret
/// parameters are the one place they're set.</item>
/// <item><b>Through the master realm's admin</b> (<c>Keycloak:AdminUsername</c> / <c>AdminPassword</c>): Identity's own service account can manage users but not clients, and its secret is one of those
/// being set.</item>
/// <item><b>Service clients</b> (<c>Keycloak:ServiceClients:{clientId}</c> = its display name, such as
/// <c>tvtracker-internal</c>, which other services use to call the sync worker) are created when the realm lacks them,
/// with their secret from <c>Keycloak:ClientSecrets</c>: a realm imported before the client was added to the realm file
/// would otherwise refuse every internal call, and only this service holds the master realm's admin.</item>
/// <item><b>Idempotent:</b> a client whose secret already matches is left alone, so in development (values equal to the
/// realm file's) nothing changes.</item>
/// <item><b>The web app's public address</b> (<c>Keycloak:WebPublicUrl</c>, set when the web app is reached through
/// one forwarded address, such as a cloud preview): added to the web client's allowed redirects, which the realm file has
/// only for localhost.</item>
/// <item><b>The phone app's https sign-in address</b> (<c>Keycloak:AppSignInUrl</c>, a deployment's
/// <c>https://PUBLIC_HOST/app/signed-in</c>): added to the mobile client's redirects beside <c>tvtracker://callback</c>. The
/// app uses it on a phone that has verified the site as the app's own.</item>
/// <item><b>A mail account</b> (<c>Keycloak:Smtp:Host</c>, <c>Port</c>, <c>From</c>, <c>User</c>, <c>Password</c>):
/// set on the realm, so the forgotten-password link can be sent, and with it new accounts must confirm their address
/// (<c>Keycloak:Smtp:VerifyEmail=false</c> to leave that off). Mail comes from the app's name, the one set in
/// Settings when there is one. Without a host and a from address, a mail account this put there earlier is taken
/// away again; one set by hand in Keycloak stays. It's a step of its own, retried apart from the rest, so a mail
/// setting Keycloak refuses doesn't hold up the secrets or Google.</item>
/// <item><b>Sign in with Google</b> (<c>Keycloak:Google:ClientId</c> and <c>:ClientSecret</c>): the realm's Google
/// identity provider is created or brought up to date, so the sign-in page offers it. Without them nothing is touched,
/// and one already in the realm stays as it is.</item>
/// <item><b>The sign-in pages' theme</b> is set on a realm that doesn't have it: one imported before the theme existed.</item>
/// <item><b>Outside development</b> the realm is also set to require HTTPS from outside addresses and to lock an
/// account for a while after repeated wrong passwords, which the realm file leaves off.</item>
/// <item><b>Retried</b> as <see cref="KeycloakRetry"/> says; when it gives up, every service using a changed secret gets
/// 401 from Keycloak until Identity restarts.</item>
/// </list>
/// </summary>
public sealed partial class RealmSecretsSeeder(KeycloakAdminClient keycloak, IConfiguration config, IHostEnvironment environment,
    IServiceScopeFactory scopes, ILogger<RealmSecretsSeeder> logger) : BackgroundService
{
    private const string WebClientId = "tvtracker-web";
    private const string MobileClientId = "tvtracker-mobile";

    /// <summary>
    /// The sign-in pages' theme: the folder of this name under the AppHost's Themes, mounted into Keycloak.
    /// </summary>
    private const string LoginTheme = "tvtracker";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var secrets = config.GetSection("Keycloak:ClientSecrets").GetChildren()
            .Where(c => c.Value is { Length: > 0 })
            .ToDictionary(c => c.Key, c => c.Value!);

        var serviceClients = config.GetSection("Keycloak:ServiceClients").GetChildren()
            .Where(c => c.Value is { Length: > 0 } && secrets.ContainsKey(c.Key))
            .ToDictionary(c => c.Key, c => c.Value!);

        var webPublicUrl = config["Keycloak:WebPublicUrl"] is { Length: > 0 } url ? $"{url.TrimEnd('/')}/*" : null;

        var appSignInUrl = config["Keycloak:AppSignInUrl"];

        await KeycloakRetry.RunAsync(logger, "set the realm's client secrets", async () =>
        {
            // Without the master realm's admin there's nothing this can set.
            if (await keycloak.GetMasterAdminTokenAsync(stoppingToken) is not { } token)
            {
                return;
            }
            foreach (var (clientId, name) in serviceClients)
            {
                if (await keycloak.EnsureServiceClientAsync(token, clientId, name, secrets[clientId], stoppingToken))
                {
                    ServiceClientCreated(logger, clientId);
                }
            }
            foreach (var (clientId, secret) in secrets)
            {
                switch (await keycloak.SetClientSecretAsync(token, clientId, secret, stoppingToken))
                {
                    case null:
                        ClientMissing(logger, clientId);
                        break;
                    case true:
                        ClientSecretSet(logger, clientId);
                        break;
                }
            }
            if (!environment.IsDevelopment() && await keycloak.HardenRealmAsync(token, stoppingToken))
            {
                RealmHardened(logger);
            }
            if (await keycloak.SetLoginThemeAsync(token, LoginTheme, stoppingToken))
            {
                LoginThemeSet(logger, LoginTheme);
            }
            // Sign in with Google, when the app has been given its Google client (Keycloak:Google:ClientId and
            // :ClientSecret, from the AppHost's google-client-id and google-client-secret).
            if (config["Keycloak:Google:ClientId"] is { Length: > 0 } googleId && config["Keycloak:Google:ClientSecret"] is { Length: > 0 } googleSecret)
            {
                var outcome = await keycloak.EnsureIdentityProviderAsync(token, "google", googleId, googleSecret, stoppingToken);
                if (outcome != "kept")
                {
                    GoogleSignInSet(logger, outcome);
                }
            }
            if (webPublicUrl is not null && await keycloak.AllowRedirectAsync(token, WebClientId, webPublicUrl, stoppingToken) == true)
            {
                RedirectAllowed(logger, webPublicUrl, WebClientId);
            }
            if (appSignInUrl is { Length: > 0 } && await keycloak.AllowRedirectAsync(token, MobileClientId, appSignInUrl, stoppingToken) == true)
            {
                RedirectAllowed(logger, appSignInUrl, MobileClientId);
            }
        }, stoppingToken);

        // A mail account for Keycloak, when the app has been given one (Keycloak:Smtp, from the AppHost's smtp-*
        // parameters): password reset then works, and new accounts confirm their address unless told not to.
        await KeycloakRetry.RunAsync(logger, "set the realm's mail account", async () =>
        {
            string? nameInSettings;
            await using (var scope = scopes.CreateAsyncScope())
            {
                nameInSettings = await scope.ServiceProvider.GetRequiredService<IdentityContext>().SiteSettings.AsNoTracking()
                    .Select(s => s.AppName).SingleOrDefaultAsync(stoppingToken);
            }
            await keycloak.ApplyMailAccountAsync(nameInSettings, stoppingToken);
            // The sign-in pages say the app's name too: the realm file has the default one.
            if (await keycloak.RenameRealmAsync(nameInSettings, stoppingToken))
            {
                RealmRenamed(logger);
            }
        }, stoppingToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Set the Keycloak realm's name, which its sign-in pages show, to the app's")]
    private static partial void RealmRenamed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Created the Keycloak service client {ClientId}")]
    private static partial void ServiceClientCreated(ILogger logger, string clientId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Keycloak has no client {ClientId} yet; its secret is set when it's created")]
    private static partial void ClientMissing(ILogger logger, string clientId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Set the secret of the Keycloak client {ClientId} from the AppHost")]
    private static partial void ClientSecretSet(ILogger logger, string clientId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Set the Keycloak realm to require HTTPS and to lock accounts after repeated wrong passwords")]
    private static partial void RealmHardened(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Set the Keycloak realm's sign-in pages to the {Theme} theme")]
    private static partial void LoginThemeSet(ILogger logger, string theme);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign in with Google: {Outcome} the Keycloak identity provider")]
    private static partial void GoogleSignInSet(ILogger logger, string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Allowed {Address} as a redirect of the Keycloak client {ClientId}")]
    private static partial void RedirectAllowed(ILogger logger, string address, string clientId);
}
