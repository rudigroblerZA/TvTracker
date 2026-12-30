using System.Net.Mail;
using TvTracker;

namespace Identity.API.Services;

/// <summary>
/// Makes sure the app's admin account (<c>Admin:Account</c>: username and password, the AppHost's <c>app-admin-password</c>)
/// exists in Keycloak with that password. The realm file has it too, but Keycloak imports the realm only on its first
/// start, so a realm made before the account was added gets it here, and the account's password is reset to the
/// configured one each start (the realm file's is the development value). It is given the role that makes it an admin
/// of the app (<see cref="AppAdmins"/>), so the account under that name has to be the app's own and not one
/// somebody registered: <see cref="KeycloakAdminClient.EnsureAdminAccountAsync"/> says how that is told, and a
/// deployment's realm lets nobody register until this is through. Retried as <see cref="KeycloakRetry"/> says.
/// <para><c>Admin:Account:Email</c> (a deployment's <c>APP_ADMIN_EMAIL</c>) is the account's address, for its mail and
/// alerts to reach someone; without one it is <c>{username}@example.com</c>, which receives no mail.</para>
/// </summary>
public sealed partial class AdminAccountSeeder(KeycloakAdminClient keycloak, IConfiguration config, ILogger<AdminAccountSeeder> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config["Admin:Account:Username"] is not { Length: > 0 } username || config["Admin:Account:Password"] is not { Length: > 0 } password)
        {
            return;
        }
        var email = config["Admin:Account:Email"]?.Trim() is { Length: > 0 } given ? given : null;
        if (email is not null && !(MailAddress.TryCreate(email, out var parsed) && parsed.Address == email))
        {
            // Keycloak would refuse it, and the account with it: better an admin without mail than none.
            AdminAddressInvalid(logger);
            email = null;
        }

        await KeycloakRetry.RunAsync(logger, "set up the admin account", async () =>
        {
            var outcome = await keycloak.EnsureAdminAccountAsync(username, password, email, "App", "Admin", stoppingToken);
            if (outcome == AdminAccountOutcome.Foreign)
            {
                // Not "ready", and nothing to try again: a person has to look.
                AdminNameTaken(logger, username);
                return;
            }
            if (outcome == AdminAccountOutcome.Reclaimed)
            {
                AdminAccountReclaimed(logger, username);
            }
            // Said every start, not only when it's new: scripts/deploy.sh waits for this line before saying sign-in works.
            AdminAccountReady(logger, username, outcome switch
            {
                AdminAccountOutcome.Created => "created",
                AdminAccountOutcome.Reclaimed => "taken over, password set",
                _ => "password set"
            });
        }, stoppingToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The admin account {Username} is ready in Keycloak ({What})")]
    private static partial void AdminAccountReady(ILogger logger, string username, string what);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Keycloak account {Username} was there before the app kept a record of its admin account, so it was taken over: its address was put back, its one-time codes, passkeys and linked accounts were removed, and it was signed out everywhere")]
    private static partial void AdminAccountReclaimed(ILogger logger, string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin:Account:Email (APP_ADMIN_EMAIL) isn't an email address, so the admin account's address is left as if none were given")]
    private static partial void AdminAddressInvalid(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The Keycloak account {Username} is NOT the admin account this app made: somebody else has taken the admin's username. It was switched off and signed out, and was not given the admin's password; there is no app admin until it is dealt with. Look at it in Keycloak's console, delete it (or give it another username), and restart Identity.API, which then creates the admin account")]
    private static partial void AdminNameTaken(ILogger logger, string username);
}
