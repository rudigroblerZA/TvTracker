namespace Identity.API.Services;

/// <summary>
/// How a connection to the mail server is protected.
/// </summary>
public enum MailEncryption
{
    /// <summary>
    /// Starts plain and upgrades (STARTTLS): what port 587 expects.
    /// </summary>
    StartTls,

    /// <summary>
    /// Encrypted from the first byte: what port 465 expects.
    /// </summary>
    Ssl,

    /// <summary>
    /// None: a test server on the same machine only.
    /// </summary>
    None
}
