using System.Diagnostics.CodeAnalysis;

namespace WebApp.Services;

/// <summary>
/// Where sign-in may send someone afterwards: a path on this site and nowhere else, so <c>/account/login</c> can't be
/// used to send a member on to another site (an open redirect).
/// </summary>
public static class ReturnUrls
{
    /// <summary>
    /// <paramref name="returnUrl"/> when it is a path on this site, and <c>/</c> when it isn't. A local path starts
    /// with one <c>/</c> that neither <c>/</c> nor <c>\</c> follows, and has no backslash or control character
    /// anywhere: a browser reads <c>\</c> as <c>/</c> and drops tabs and line breaks before it reads the address, so
    /// <c>/\evil.example</c> and <c>/&lt;tab&gt;/evil.example</c> are both <c>//evil.example</c>, another site.
    /// </summary>
    public static string Safe(string? returnUrl) => IsLocal(returnUrl) ? returnUrl : "/";

    public static bool IsLocal([NotNullWhen(true)] string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl) || returnUrl[0] != '/')
        {
            return false;
        }

        if (returnUrl.Length > 1 && returnUrl[1] == '/')
        {
            return false;
        }

        foreach (var c in returnUrl)
        {
            if (c == '\\' || char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }
}
