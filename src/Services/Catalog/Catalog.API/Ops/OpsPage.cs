using TvTracker;

namespace Catalog.API.Apis;

/// <summary>
/// The ops dashboard page (Ops/ops.html, embedded in the assembly). It loads its data from /ops/stats. "{app}" in the
/// file stands for the app's name, "{back}" for the link back to Settings.
/// </summary>
internal static class OpsPage
{
    private static readonly string Template = Load();

    /// <param name="fromSettings">Whether the page is the one admins open from the settings page (the web app's /ops):
    /// it then has a link back there. The developer's page on Catalog.API has no settings page beside it.</param>
    public static string Html(Branding brand, bool fromSettings = false) => Template
        .Replace("{app}", System.Net.WebUtility.HtmlEncode(brand.AppName))
        .Replace("{back}", fromSettings ? """<a class="back" href="settings#admin">‹ Settings</a>""" : "");

    private static string Load()
    {
        using var stream = typeof(OpsPage).Assembly.GetManifestResourceStream("Catalog.API.Ops.ops.html")
            ?? throw new InvalidOperationException("Ops/ops.html isn't embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
