namespace Identity.API.Services;

/// <summary>
/// The mail (SMTP) account Keycloak sends through (<c>Keycloak:Smtp</c>).
/// </summary>
/// <param name="From">The address its mail comes from.</param>
/// <param name="FromName">The name shown beside it: the app's.</param>
/// <param name="User">The account's user name; null for a server that asks for none.</param>
public sealed record MailAccount(string Host, int Port, string From, string FromName, string? User, string? Password, MailEncryption Encryption)
{
    /// <summary>
    /// The account in configuration, or null when there's none (no host or no from address): nothing is then set
    /// in the realm, and one put there by hand stays.
    /// <list type="bullet">
    /// <item><b>Port:</b> 587 when not given.</item>
    /// <item><b>Encryption:</b> <c>Keycloak:Smtp:Encryption</c> (starttls, ssl or none) when given; else SSL on
    /// port 465, none on 25 and 1025 for a server that asks for no sign-in (a local test server), and STARTTLS on
    /// anything else, so a user name and password are never sent in the clear unless that was asked for.</item>
    /// </list>
    /// </summary>
    public static MailAccount? FromConfiguration(IConfiguration configuration, string appName)
    {
        var section = configuration.GetSection("Keycloak:Smtp");
        if (Text(section["Host"]) is not { } host || Text(section["From"]) is not { } from)
        {
            return null;
        }
        var port = int.TryParse(section["Port"], out var given) && given is > 0 and < 65536 ? given : 587;
        var user = Text(section["User"]);
        var encryption = Text(section["Encryption"])?.ToLowerInvariant() switch
        {
            "ssl" or "tls" => MailEncryption.Ssl,
            "starttls" => MailEncryption.StartTls,
            "none" => MailEncryption.None,
            _ => port switch { 465 => MailEncryption.Ssl, 25 or 1025 when user is null => MailEncryption.None, _ => MailEncryption.StartTls }
        };
        return new MailAccount(host, port, from, Text(section["FromName"]) ?? appName, user, Text(section["Password"]), encryption);
    }

    /// <summary>
    /// Whether new accounts confirm their address (<c>Keycloak:Smtp:VerifyEmail</c>): yes unless it says false, no,
    /// off or 0. Anything else, a typo included, leaves it on.
    /// </summary>
    public static bool VerifiesAddresses(IConfiguration configuration) =>
        Text(configuration["Keycloak:Smtp:VerifyEmail"])?.ToLowerInvariant() is not ("false" or "no" or "off" or "0");

    /// <summary>
    /// The name mail comes from: the one an admin set in Settings, else the one the app was started with.
    /// </summary>
    public static string AppName(IConfiguration configuration, string? fromSettings) =>
        Text(fromSettings) ?? Text(configuration["Branding:AppName"]) ?? TvTracker.Branding.DefaultAppName;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
