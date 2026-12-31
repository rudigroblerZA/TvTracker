using System.Net;
using System.Text.Json.Nodes;
using TvTracker;

namespace Identity.API.Services;

/// <summary>
/// What <see cref="KeycloakAdminClient.EnsureAdminAccountAsync"/> found and did.
/// </summary>
public enum AdminAccountOutcome
{
    /// <summary>There was no such account: it was created.</summary>
    Created,

    /// <summary>The account is the one the app made: it has the configured password again.</summary>
    PasswordSet,

    /// <summary>An account nobody had recorded as the app's was taken over: nothing its earlier holder could sign in
    /// with is left.</summary>
    Reclaimed,

    /// <summary>The app's own account is on record and this isn't it: somebody else holds the name. It was switched
    /// off, and is not the admin.</summary>
    Foreign
}

public sealed partial class KeycloakAdminClient
{
    /// <summary>
    /// The realm attribute naming the id of the account the app made its admin. Only Keycloak's own admin can write
    /// it, so nobody who registers can claim to be that account.
    /// </summary>
    private const string AdminMark = "tvtracker.adminAccount";

    /// <summary>
    /// The realm attribute a deployment's realm file carries ("true") beside <c>registrationAllowed: false</c>
    /// (<c>scripts/deploy.sh</c>): nobody can register until the admin account is the app's, and then registration is
    /// opened and the attribute taken away, once. A realm without it (development's, or one where an operator closed
    /// registration later) keeps registration as it is.
    /// </summary>
    private const string RegistrationHeld = "tvtracker.registrationHeld";

    /// <summary>
    /// The realm attribute that says ("true") the accounts named in configuration have been given their roles, which
    /// is done once (<see cref="EnsureRolesAsync"/>).
    /// </summary>
    private const string RolesMark = "tvtracker.rolesGiven";

    /// <summary>
    /// One at a time for whoever reads the realm's attributes and writes them back (Keycloak drops the ones a save
    /// leaves out), so the seeders, which run side by side, can't undo each other's.
    /// </summary>
    private static readonly SemaphoreSlim RealmAttributes = new(1, 1);

    /// <summary>
    /// Makes sure the app's admin account exists with this password and the admin role, and that it is the app's own:
    /// on a realm that lets people register, anyone can take a name that is free.
    /// <list type="bullet">
    /// <item><b>Whose it is</b> goes by the id in the realm's <see cref="AdminMark"/> attribute, written here when
    /// the account is created or taken over, never by its username, address or name, which a registrant chooses.</item>
    /// <item><b>No such account:</b> created, and recorded. One on record that is gone is taken off it first; should
    /// this stop between the two, what is under the name next time is taken over, as from before there was a record.</item>
    /// <item><b>The recorded account:</b> its password is reset to the configured one, and its address set to
    /// <paramref name="configuredEmail"/> when one is given; without one it keeps the address it has.</item>
    /// <item><b>Another account under the name</b> while the app's is on record: it is never given the password. It
    /// is switched off and signed out, is given no role, and is left for a person to look at.</item>
    /// <item><b>An account from before there was a record</b> (the realm file's in development, or a deployment made
    /// before this): there is no telling who made it, so it is taken over rather than trusted: it gets the password,
    /// every other way to sign in is removed, its address is set as a new account's would be (a password-reset
    /// link would go to whoever set another), and last it is signed out everywhere; then it is recorded.</item>
    /// <item><b>The roles</b> (<see cref="AppAdmins"/>) are made when the realm hasn't them, and the account is given
    /// the admin's; see <see cref="EnsureRolesAsync"/> for who else is, once.</item>
    /// <item><b>Registration</b> is opened only after that, on a realm that was holding it
    /// (<see cref="RegistrationHeld"/>).</item>
    /// <item><b>Without Keycloak's admin</b> (<c>Keycloak:AdminUsername</c>) nothing can be recorded or read, and
    /// this does what <see cref="EnsureUserAsync"/> does, with a warning: no role is made or given. The AppHost always
    /// gives it.</item>
    /// </list>
    /// </summary>
    /// <param name="configuredEmail">The account's address; null for <c>{username}@example.com</c>, which receives no
    /// mail. One that another account holds, or that Keycloak won't take, is left out with a warning.</param>
    public async Task<AdminAccountOutcome> EnsureAdminAccountAsync(string username, string password, string? configuredEmail, string firstName, string lastName,
        CancellationToken cancellationToken)
    {
        var email = configuredEmail ?? $"{username}@example.com";
        if (await GetMasterAdminTokenAsync(cancellationToken) is not { } master)
        {
            AdminAccountUnchecked(logger, username);
            return await EnsureUserAsync(username, password, email, firstName, lastName, cancellationToken)
                ? AdminAccountOutcome.Created
                : AdminAccountOutcome.PasswordSet;
        }

        var realm = await GetRealmAsync(master, cancellationToken);
        var recorded = realm?["attributes"]?[AdminMark]?.GetValue<string>();
        var token = await GetAdminTokenAsync(cancellationToken);
        AdminAccountOutcome outcome;
        string id;
        if (await FindUserAsync(token, username, cancellationToken) is not { } user)
        {
            if (recorded is { Length: > 0 })
            {
                // The one on record is gone. The record goes before the new account is made: were anything to fail
                // between the two, the next attempt would take the new one for somebody else's and switch it off.
                // With no record it is taken over instead, which does the app's own account no harm.
                await MarkAdminAccountAsync(master, null, cancellationToken);
            }
            var created = await CreateAsync(email);
            if (!created && await FindUserAsync(token, username, cancellationToken) is null)
            {
                // The name is free, so it is the address: another account holds it, or Keycloak won't take it.
                WarnOfRefusedAddress();
                created = await CreateAsync(UnheldAddress());
            }
            if (!created)
            {
                // Somebody else's, made since the lookup: not this one's to call its own. The next attempt finds what
                // is there and deals with it as found: this one made nothing, so what was on record still is, and
                // tells it that the account isn't the app's.
                if (recorded is { Length: > 0 })
                {
                    await MarkAdminAccountAsync(master, recorded, cancellationToken);
                }
                throw new InvalidOperationException($"Keycloak has an account with the username {username} already.");
            }
            id = (await FindUserAsync(token, username, cancellationToken))?["id"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"Keycloak doesn't have the account {username} it just created.");
            outcome = AdminAccountOutcome.Created;
        }
        else
        {
            id = user["id"]?.GetValue<string>() ?? throw new InvalidOperationException($"Keycloak gave the account {username} without an id.");
            if (recorded is { Length: > 0 } && recorded != id)
            {
                await SendAsync<JsonNode>(HttpMethod.Put, $"{Users}/{id}", token, With(user, ("enabled", false)), cancellationToken);
                await SendAsync<JsonNode>(HttpMethod.Post, $"{Users}/{id}/logout", token, null, cancellationToken);
                return AdminAccountOutcome.Foreign;
            }
            if (recorded == id)
            {
                await ResetPasswordAsync(token, id, password, cancellationToken);
                if (configuredEmail is not null && !await SetAddressAsync(token, user, id, configuredEmail, cancellationToken))
                {
                    WarnOfRefusedAddress();
                }
                outcome = AdminAccountOutcome.PasswordSet;
            }
            else
            {
                if (!await ReclaimAsync(token, user, id, password, email, cancellationToken))
                {
                    WarnOfRefusedAddress();
                }
                outcome = AdminAccountOutcome.Reclaimed;
            }
        }

        await EnsureRolesAsync(master, id, carryOver: realm?["attributes"]?[RolesMark]?.GetValue<string>() != "true", cancellationToken);
        if (await RecordAdminAccountAsync(master, id, cancellationToken))
        {
            RegistrationOpened(logger);
        }
        return outcome;

        // Only of one somebody asked for: the made-up one makes no difference to anyone.
        void WarnOfRefusedAddress()
        {
            if (configuredEmail is not null)
            {
                AdminAddressRefused(logger, username);
            }
        }

        // False when the username or the address is another account's, or the configured address is one Keycloak won't take.
        async Task<bool> CreateAsync(string address)
        {
            var (status, _) = await SendAsync<JsonNode>(HttpMethod.Post, Users, token, new JsonObject
            {
                ["username"] = username,
                ["email"] = address,
                ["firstName"] = firstName,
                ["lastName"] = lastName,
                ["enabled"] = true,
                ["emailVerified"] = true,
                ["credentials"] = new JsonArray(new JsonObject { ["type"] = "password", ["value"] = password, ["temporary"] = false })
            }, cancellationToken, address == configuredEmail ? AddressRefused : [HttpStatusCode.Conflict]);
            return !AddressRefused.Contains(status);
        }
    }

    /// <summary>
    /// What Keycloak answers for an address it won't give an account: another has it (409), or it isn't one by its own
    /// rules (400), which are stricter than ours. Neither may keep the app from having its admin.
    /// </summary>
    private static readonly HttpStatusCode[] AddressRefused = [HttpStatusCode.Conflict, HttpStatusCode.BadRequest];

    /// <summary>
    /// Sets the address of the app's own admin account, as one that needs no confirming; false when another account
    /// holds it or Keycloak won't take it, and then this one's stays as it is. Nothing is sent when it is so already.
    /// </summary>
    private async Task<bool> SetAddressAsync(string token, JsonObject user, string id, string email, CancellationToken cancellationToken)
    {
        // Keycloak keeps addresses in lower case.
        if (string.Equals(user["email"]?.GetValue<string>(), email, StringComparison.OrdinalIgnoreCase) && user["emailVerified"]?.GetValue<bool>() == true)
        {
            return true;
        }
        var (status, _) = await SendAsync<JsonNode>(HttpMethod.Put, $"{Users}/{id}", token, With(user, ("email", email), ("emailVerified", true)),
            cancellationToken, AddressRefused);
        return !AddressRefused.Contains(status);
    }

    /// <summary>
    /// Leaves an account with nothing its holder so far could get in with: the password, one-time codes, passkeys,
    /// linked outside accounts, the address a reset link would go to, a step still asked of them at sign-in, and the
    /// sessions and tokens they have now.
    /// <para>In that order: the ways in go first and the sessions last, so nobody signs in again with what is about to
    /// go and keeps that session. They are ended whatever became of the address, and an address another account
    /// holds (Keycloak answers 409) doesn't stop the rest: the account gets one nobody holds, and this
    /// answers false.</para>
    /// </summary>
    private async Task<bool> ReclaimAsync(string token, JsonObject user, string id, string password, string email, CancellationToken cancellationToken)
    {
        await ResetPasswordAsync(token, id, password, cancellationToken);

        var (_, credentials) = await SendAsync<JsonArray>(HttpMethod.Get, $"{Users}/{id}/credentials", token, null, cancellationToken);
        foreach (var credential in (credentials ?? []).OfType<JsonObject>())
        {
            if (credential["type"]?.GetValue<string>() != "password" && credential["id"]?.GetValue<string>() is { } credentialId)
            {
                await SendAsync<JsonNode>(HttpMethod.Delete, $"{Users}/{id}/credentials/{Uri.EscapeDataString(credentialId)}", token, null,
                    cancellationToken, HttpStatusCode.NotFound);
            }
        }

        var (_, links) = await SendAsync<JsonArray>(HttpMethod.Get, $"{Users}/{id}/federated-identity", token, null, cancellationToken);
        foreach (var provider in (links ?? []).Select(l => l?["identityProvider"]?.GetValue<string>()).OfType<string>())
        {
            await SendAsync<JsonNode>(HttpMethod.Delete, $"{Users}/{id}/federated-identity/{Uri.EscapeDataString(provider)}", token, null,
                cancellationToken, HttpStatusCode.NotFound);
        }

        try
        {
            var (status, _) = await SendAsync<JsonNode>(HttpMethod.Put, $"{Users}/{id}", token, Reclaimed(user, email), cancellationToken,
                AddressRefused);
            if (AddressRefused.Contains(status))
            {
                // Another account has the address, which whoever held this one may have seen to.
                await SendAsync<JsonNode>(HttpMethod.Put, $"{Users}/{id}", token, Reclaimed(user, UnheldAddress()), cancellationToken);
            }
            return !AddressRefused.Contains(status);
        }
        finally
        {
            await SendAsync<JsonNode>(HttpMethod.Post, $"{Users}/{id}/logout", token, null, cancellationToken);
        }
    }

    /// <summary>
    /// An address for the admin account when another account holds its own. Made up here, it can't be taken already,
    /// or guessed and taken first; example.com receives no mail.
    /// </summary>
    private static string UnheldAddress() => $"app-admin-{Guid.NewGuid():N}@example.com";

    private static JsonObject Reclaimed(JsonObject user, string email) =>
        With(user, ("email", email), ("emailVerified", true), ("enabled", true), ("requiredActions", new JsonArray()));

    /// <summary>
    /// Makes the realm's admin and moderator roles and gives the app's admin account the first.
    /// <para><b><paramref name="carryOver"/>:</b> before there were roles, admins and moderators were the usernames in
    /// <c>Admin:Users</c> and <c>Moderation:Users</c>. The first time through on a realm, accounts that have those
    /// names are given the role they had in effect, each with a line in the log. Never again after that
    /// (<see cref="RolesMark"/>): a name with no account yet would be a role for whoever registers it.</para>
    /// </summary>
    private async Task EnsureRolesAsync(string master, string adminId, bool carryOver, CancellationToken cancellationToken)
    {
        var admin = await EnsureRoleAsync(master, AppAdmins.AdminRole, "Admin of the app: its settings, plans, books and moderation", cancellationToken);
        var moderator = await EnsureRoleAsync(master, AppAdmins.ModeratorRole, "Moderator of the app's posts and corrections", cancellationToken);
        await GiveRoleAsync(master, adminId, admin, cancellationToken);
        if (!carryOver)
        {
            return;
        }
        foreach (var (section, role) in new[] { ("Admin:Users", admin), ("Moderation:Users", moderator) })
        {
            foreach (var name in (configuration.GetSection(section).Get<string[]>() ?? []).Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                var roleName = role["name"]!.GetValue<string>();
                if ((await FindUserAsync(master, name, cancellationToken))?["id"]?.GetValue<string>() is not { } id)
                {
                    RoleNotCarriedOver(logger, name, section, roleName);
                }
                else if (id != adminId)
                {
                    await GiveRoleAsync(master, id, role, cancellationToken);
                    RoleCarriedOver(logger, name, section, roleName);
                }
            }
        }
    }

    /// <summary>
    /// The realm role as Keycloak gives it (its id is needed to give it to anyone), made first when there is none.
    /// </summary>
    private async Task<JsonObject> EnsureRoleAsync(string master, string name, string description, CancellationToken cancellationToken)
    {
        var url = $"{RealmUrl}/roles/{name}";
        if ((await SendAsync<JsonObject>(HttpMethod.Get, url, master, null, cancellationToken, HttpStatusCode.NotFound)).Body is { } role)
        {
            return role;
        }
        await SendAsync<JsonNode>(HttpMethod.Post, $"{RealmUrl}/roles", master, new JsonObject { ["name"] = name, ["description"] = description },
            cancellationToken, HttpStatusCode.Conflict);
        return (await SendAsync<JsonObject>(HttpMethod.Get, url, master, null, cancellationToken)).Body
            ?? throw new InvalidOperationException($"Keycloak doesn't have the role {name} it just made.");
    }

    /// <summary>
    /// Gives an account a role; Keycloak takes one it has already without complaint.
    /// </summary>
    private async Task GiveRoleAsync(string master, string userId, JsonObject role, CancellationToken cancellationToken) =>
        await SendAsync<JsonNode>(HttpMethod.Post, $"{Users}/{userId}/role-mappings/realm", master, new JsonArray(role.DeepClone()), cancellationToken);

    /// <summary>
    /// Records <paramref name="id"/> as the app's admin account on the realm, and that the roles were given out, and
    /// opens registration when the realm was holding it for this (true). Nothing is sent when all are so already.
    /// </summary>
    private async Task<bool> RecordAdminAccountAsync(string master, string id, CancellationToken cancellationToken)
    {
        await RealmAttributes.WaitAsync(cancellationToken);
        try
        {
            var realm = await GetRealmAsync(master, cancellationToken);
            var attributes = realm?["attributes"] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject();
            var held = attributes[RegistrationHeld]?.GetValue<string>() == "true";
            if (!held && attributes[AdminMark]?.GetValue<string>() == id && attributes[RolesMark]?.GetValue<string>() == "true")
            {
                return false;
            }
            // All of them go back: Keycloak drops the ones a save leaves out.
            attributes[AdminMark] = id;
            attributes[RolesMark] = "true";
            attributes.Remove(RegistrationHeld);
            var wanted = new JsonObject { ["attributes"] = attributes };
            if (held)
            {
                wanted["registrationAllowed"] = true;
            }
            await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, master, wanted, cancellationToken);
            return held;
        }
        finally
        {
            RealmAttributes.Release();
        }
    }

    /// <summary>
    /// Puts <paramref name="id"/> on the realm's record as the app's admin account, or with null takes off the one
    /// there, and leaves everything else there as it is.
    /// </summary>
    private async Task MarkAdminAccountAsync(string master, string? id, CancellationToken cancellationToken)
    {
        await RealmAttributes.WaitAsync(cancellationToken);
        try
        {
            var realm = await GetRealmAsync(master, cancellationToken);
            var attributes = realm?["attributes"] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject();
            attributes.Remove(AdminMark);
            if (id is not null)
            {
                attributes[AdminMark] = id;
            }
            await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, master, new JsonObject { ["attributes"] = attributes }, cancellationToken);
        }
        finally
        {
            RealmAttributes.Release();
        }
    }

    /// <summary>
    /// A copy of what Keycloak gave for a user with these properties set, to send back whole as its console does.
    /// </summary>
    private static JsonObject With(JsonObject user, params (string Name, JsonNode? Value)[] changes)
    {
        var changed = (JsonObject)user.DeepClone();
        foreach (var (name, value) in changes)
        {
            changed[name] = value;
        }
        return changed;
    }

    private async Task<JsonObject?> FindUserAsync(string token, string username, CancellationToken cancellationToken)
    {
        var (_, found) = await SendAsync<JsonArray>(HttpMethod.Get, $"{Users}?username={Uri.EscapeDataString(username)}&exact=true", token, null,
            cancellationToken);
        return found?.FirstOrDefault() as JsonObject;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak wouldn't give the admin account {Username} its configured address (APP_ADMIN_EMAIL): another account holds it, or it isn't a valid address. Free it or correct it, and restart Identity.API")]
    private static partial void AdminAddressRefused(ILogger logger, string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "This service has no Keycloak admin (Keycloak:AdminUsername), so it can't tell whether the account {Username} is the one it made: an account under that name is given the admin's password as it is, and nobody is given the admin or moderator role")]
    private static partial void AdminAccountUnchecked(ILogger logger, string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gave the account {Username} the role {Role}, because {Section} named it. That list isn't read again: check that the account belongs to who you meant, and give or take the role in Keycloak from now on (README, Making someone else an admin)")]
    private static partial void RoleCarriedOver(ILogger logger, string username, string section, string role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Section} names {Username}, who has no account, so nobody was given the role {Role}. That list isn't read again: once they have registered, give them the role in Keycloak (README, Making someone else an admin)")]
    private static partial void RoleNotCarriedOver(ILogger logger, string username, string section, string role);

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened registration in Keycloak: the admin account is the app's")]
    private static partial void RegistrationOpened(ILogger logger);
}
