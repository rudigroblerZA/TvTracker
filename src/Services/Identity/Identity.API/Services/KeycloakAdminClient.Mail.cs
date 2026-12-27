using System.Text.Json.Nodes;

namespace Identity.API.Services;

public sealed partial class KeycloakAdminClient
{
    /// <summary>
    /// Brings the realm's mail account in line with configuration (<see cref="MailAccount.FromConfiguration"/>),
    /// on start: set when the app has one, taken away when it had one and no longer does. Mail comes from the
    /// app's name, <paramref name="nameInSettings"/> when an admin has set one. Nothing happens when this service
    /// has no Keycloak admin.
    /// </summary>
    public async Task ApplyMailAccountAsync(string? nameInSettings, CancellationToken cancellationToken)
    {
        if (await GetMasterAdminTokenAsync(cancellationToken) is not { } token)
        {
            return;
        }
        // Both read the realm's attributes and write them back, as the admin account's record does.
        await RealmAttributes.WaitAsync(cancellationToken);
        try
        {
            if (MailAccount.FromConfiguration(configuration, MailAccount.AppName(configuration, nameInSettings)) is not { } mail)
            {
                if (await ClearMailAccountAsync(token, cancellationToken))
                {
                    MailAccountRemoved(logger);
                }
            }
            else if (await SetMailAccountAsync(token, mail, MailAccount.VerifiesAddresses(configuration), cancellationToken))
            {
                MailAccountSet(logger, mail.Host, mail.Port, mail.FromName, mail.From);
            }
        }
        finally
        {
            RealmAttributes.Release();
        }
    }

    /// <summary>
    /// The name Keycloak's mail comes from, kept in step with the app's when an admin saves the settings. It changes
    /// the name and nothing else, and only on a mail account the app set: one set by hand in Keycloak's console, and
    /// whether addresses are confirmed, are left as they are. The rest of the account goes back as the realm has it;
    /// Keycloak gives the password as a mask and keeps the stored one when it gets the mask back, as its own console
    /// relies on.
    /// </summary>
    public async Task RenameMailAsync(string? nameInSettings, CancellationToken cancellationToken)
    {
        if (await GetMasterAdminTokenAsync(cancellationToken) is not { } token)
        {
            return;
        }
        var name = MailAccount.FromConfiguration(configuration, MailAccount.AppName(configuration, nameInSettings))?.FromName;
        var realm = await GetRealmAsync(token, cancellationToken);
        if (name is null || !MailIsTheApps(realm) || realm?["smtpServer"] is not JsonObject current || current["fromDisplayName"]?.GetValue<string>() == name)
        {
            return;
        }
        var renamed = (JsonObject)current.DeepClone();
        renamed["fromDisplayName"] = name;
        await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, token, new JsonObject { ["smtpServer"] = renamed }, cancellationToken);
        MailRenamed(logger, name);
    }

    /// <summary>
    /// The account as Keycloak's realm holds it, without the password.
    /// </summary>
    private static JsonObject SmtpSettings(MailAccount mail) => new()
    {
        ["host"] = mail.Host,
        ["port"] = mail.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["from"] = mail.From,
        ["fromDisplayName"] = mail.FromName,
        ["auth"] = mail.User is null ? "false" : "true",
        ["user"] = mail.User ?? "",
        ["starttls"] = mail.Encryption == MailEncryption.StartTls ? "true" : "false",
        ["ssl"] = mail.Encryption == MailEncryption.Ssl ? "true" : "false"
    };

    /// <summary>
    /// The same with the password, when there is one: what's sent.
    /// </summary>
    private static JsonObject SmtpServer(MailAccount mail)
    {
        var server = SmtpSettings(mail);
        if (mail.Password is not null)
        {
            server["password"] = mail.Password;
        }
        return server;
    }

    /// <summary>
    /// Gives the realm a mail account, so Keycloak can send what it has to: the link to reset a forgotten password,
    /// and the one that confirms a new account's address. Returns whether anything changed.
    /// <list type="bullet">
    /// <item><b>Confirming addresses</b> (<paramref name="verifyEmail"/>) is switched on with it, since it's the
    /// mail account that makes it possible: a new account then can't be used until its address is confirmed, and
    /// the app's own emails go only to addresses that are someone's.</item>
    /// <item><b>Accounts that are already there</b> count as confirmed when confirming is first switched on: their
    /// owners have been using them, and one registered with a mistyped address could otherwise never sign in
    /// again.</item>
    /// <item><b>Marked as the app's</b> (a realm attribute), so <see cref="ClearMailAccountAsync"/> can tell it from
    /// one somebody set in Keycloak's console.</item>
    /// <item><b>The password is always sent:</b> Keycloak never gives a stored one back, so there's nothing to
    /// compare it with; "changed" is judged on everything else.</item>
    /// </list>
    /// </summary>
    private async Task<bool> SetMailAccountAsync(string token, MailAccount mail, bool verifyEmail, CancellationToken cancellationToken)
    {
        var realm = await GetRealmAsync(token, cancellationToken);
        var verifying = realm?["verifyEmail"]?.GetValue<bool>() == true;
        var wanted = SmtpSettings(mail);
        var current = realm?["smtpServer"] as JsonObject;
        var same = current is not null && wanted.All(w => current[w.Key]?.GetValue<string>() == w.Value!.GetValue<string>())
            && verifying == verifyEmail && realm?["resetPasswordAllowed"]?.GetValue<bool>() == true
            && MailIsTheApps(realm);
        // Before the switch, so a failure part-way is retried rather than leaving people held at the door.
        if (verifyEmail && !verifying)
        {
            await ConfirmExistingAddressesAsync(token, cancellationToken);
        }
        await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, token, new JsonObject
        {
            ["smtpServer"] = SmtpServer(mail),
            ["verifyEmail"] = verifyEmail,
            ["resetPasswordAllowed"] = true,
            ["attributes"] = WithMailMark(realm, true)
        }, cancellationToken);
        return !same;
    }

    /// <summary>
    /// Takes away the mail account <see cref="SetMailAccountAsync"/> put on the realm, when the app no longer has
    /// one, and stops asking new accounts to confirm their address and offering to reset a password (the mail couldn't
    /// be sent). Returns whether
    /// there was one to take away; a mail account set by hand in Keycloak's console isn't the app's and stays.
    /// </summary>
    private async Task<bool> ClearMailAccountAsync(string token, CancellationToken cancellationToken)
    {
        var realm = await GetRealmAsync(token, cancellationToken);
        if (!MailIsTheApps(realm))
        {
            return false;
        }
        await SendAsync<JsonNode>(HttpMethod.Put, RealmUrl, token,
            new JsonObject
            {
                ["smtpServer"] = new JsonObject(),
                ["verifyEmail"] = false,
                ["resetPasswordAllowed"] = false,
                ["attributes"] = WithMailMark(realm, false)
            },
            cancellationToken);
        return true;
    }

    private static bool MailIsTheApps(JsonObject? realm) => realm?["attributes"]?[MailMark]?.GetValue<string>() == "true";

    /// <summary>
    /// The realm's attributes with the mark set. All of them go back: Keycloak drops the ones a save leaves out.
    /// </summary>
    private static JsonObject WithMailMark(JsonObject? realm, bool theApps)
    {
        var attributes = realm?["attributes"] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject();
        attributes[MailMark] = theApps ? "true" : "false";
        return attributes;
    }

    /// <summary>
    /// Marks the address of every account that has one as confirmed.
    /// </summary>
    private async Task ConfirmExistingAddressesAsync(string token, CancellationToken cancellationToken)
    {
        const int Page = 200;
        var ids = new List<string>();
        for (var first = 0; ; first += Page)
        {
            var (_, users) = await SendAsync<JsonArray>(HttpMethod.Get, $"{Users}?emailVerified=false&briefRepresentation=true&first={first}&max={Page}",
                token, null, cancellationToken);
            ids.AddRange((users ?? []).OfType<JsonObject>()
                .Where(u => u["email"]?.GetValue<string>() is { Length: > 0 } && u["id"] is not null)
                .Select(u => u["id"]!.GetValue<string>()));
            if (users is null || users.Count < Page)
            {
                break;
            }
        }
        foreach (var id in ids)
        {
            await SendAsync<JsonNode>(HttpMethod.Put, $"{Users}/{id}", token, new JsonObject { ["emailVerified"] = true }, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Took the mail account off the Keycloak realm: the app no longer has one")]
    private static partial void MailAccountRemoved(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Keycloak sends mail through {Host}:{Port} as {FromName} <{From}>")]
    private static partial void MailAccountSet(ILogger logger, string host, int port, string fromName, string from);

    [LoggerMessage(Level = LogLevel.Information, Message = "Keycloak's mail now comes from {Name}")]
    private static partial void MailRenamed(ILogger logger, string name);
}
