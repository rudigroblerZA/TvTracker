namespace TvTracker.UI.Services;

/// <summary>
/// Which page of the app a link from outside opens. Any app on the phone can send one, so what comes out is only ever a
/// path within the app: an address that isn't one (<c>javascript:</c>, another site) would be opened by the web view,
/// with the member signed in. Here and not in the phone app, so it is tested (<c>DeepLinksTests</c>).
/// </summary>
public static class DeepLinks
{
    /// <summary>
    /// The site's pages that open in the app: the same list as MainActivity's filter, which Android matches before the
    /// address is tidied up ("/shows/../ops" is under /shows/ to it), so it is gone by again here, after.
    /// </summary>
    public static readonly IReadOnlyList<string> SitePaths =
        ["/shows/", "/episodes/", "/people/", "/lists/", "/l/", "/users/", "/groups/", "/universes/", "/invite/", "/family/join/"];

    /// <summary>
    /// The site's page where a phone's sign-in comes back to: the app names it to Keycloak and takes the address, and
    /// the web app serves it to a browser that loads it all the same. The AppHost allows it in Keycloak.
    /// </summary>
    public const string SignedInPath = "/app/signed-in";

    /// <summary>
    /// tvtracker://shows/{id} and https://<paramref name="siteHost"/>/shows/{id} → "/shows/{id}"; null for a link that is
    /// neither. Sign-in callbacks (tvtracker://callback) are WebAuthenticator's.
    /// </summary>
    public static string? PathOf(Uri link, string siteHost)
    {
        string path;
        if (link.Scheme == Uri.UriSchemeHttps && link.IsDefaultPort && string.Equals(link.Host, siteHost, StringComparison.OrdinalIgnoreCase))
        {
            // A web page's address, its query and all.
            path = link.PathAndQuery;
            if (!SitePaths.Any(p => path.StartsWith(p, StringComparison.Ordinal)))
            {
                return null;
            }
        }
        else if (link.Scheme == "tvtracker" && link.Host is { Length: > 0 } and not "callback")
        {
            path = $"/{link.Host}{link.AbsolutePath}".TrimEnd('/');
        }
        else
        {
            return null;
        }
        // One slash and no more: a browser takes "//host" and "/\host" for another site.
        return path.Length > 1 && path[0] == '/' && path[1] is not ('/' or '\\') ? path : null;
    }
}
