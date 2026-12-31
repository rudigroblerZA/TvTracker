namespace TvTracker.UI.Services;

/// <summary>
/// What a failed renewal of the phone app's sign-in means. Only the sign-in server saying no ends it. Anything else
/// (the server restarting, a proxy's error page, a connection that dropped half way) says nothing about the member, who
/// stays signed in and is served as without a connection until a renewal gets through.
/// </summary>
public static class SignInRenewal
{
    /// <summary>
    /// The token endpoint's own refusals (RFC 6749, 5.2). The client library gives these as they are, and for any other
    /// failure the HTTP status in words ("Bad Gateway") or the exception's message.
    /// </summary>
    private static readonly HashSet<string> Refusals = ["invalid_grant", "invalid_client", "unauthorized_client"];

    public static bool IsRefused(string? error) => error is not null && Refusals.Contains(error);
}
