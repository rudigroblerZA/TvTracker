using System.Reflection;

namespace TvTracker.UI.Services;

/// <summary>
/// Which build of the app this is, for the About page.
/// <list type="bullet">
/// <item><b>The phone</b> gives the store's two numbers: the version people see (ApplicationDisplayVersion) and the
/// build number uploads are ordered by (ApplicationVersion).</item>
/// <item><b>The web</b> has no such counter: its build is the commit it was built from, which the .NET SDK puts
/// after the version ("1.0.0+68d07348fa…") when it builds in a checkout (<see cref="Of"/>).</item>
/// </list>
/// </summary>
/// <param name="Version">The version people see, such as "1.0".</param>
/// <param name="Build">The build number, or the commit's first seven characters; null when the build doesn't say.</param>
public sealed record BuildInfo(string Version, string? Build)
{
    private const int CommitLength = 7;

    /// <summary>
    /// From an assembly's informational version: what is before the "+" is the version, what is after it the build.
    /// A commit (forty hex digits) is cut to the seven git shows; anything else after the "+" is kept whole.
    /// </summary>
    public static BuildInfo Parse(string? informationalVersion)
    {
        var text = informationalVersion?.Trim() ?? "";
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        var version = (plus < 0 ? text : text[..plus]).Trim();
        var build = plus < 0 ? "" : text[(plus + 1)..].Trim();
        if (build.Length > CommitLength && build.All(Uri.IsHexDigit))
        {
            build = build[..CommitLength];
        }
        return new(version.Length > 0 ? version : "0.0", build.Length > 0 ? build : null);
    }

    /// <summary>
    /// The build of <paramref name="assembly"/> (the host's own), or an unknown one when there is none to ask.
    /// </summary>
    public static BuildInfo Of(Assembly? assembly) =>
        Parse(assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
}
