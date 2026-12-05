using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// The links to where a show can be watched, as the show page gives them: up top and under "Where to watch".
/// </summary>
public static class WatchLinks
{
    /// <summary>
    /// The first streaming service with a link to the show's page or a search for it, for the button up top.
    /// </summary>
    public static WatchProvider? Now(ShowDetail show) => show.WatchProviders.FirstOrDefault(p => p.Type is WatchProviderType.Stream or WatchProviderType.Free
        && p.Link is WatchLink.Title or WatchLink.Search);

    /// <summary>
    /// With affiliate links on, the web app's <c>/go</c> redirect, which counts the click and sends the viewer on (through an
    /// affiliate program when one covers the service); the provider's own link otherwise. The web app's address on the phone
    /// too, so the click opens in the browser and is counted there.
    /// </summary>
    public static string? Href(ShowDetail show, WatchProvider provider, string surface, bool tracked, string publicWebAddress) =>
        !tracked ? provider.Url
        : $"{publicWebAddress}go/{show.Id}?provider={Uri.EscapeDataString(provider.ProviderName)}&type={(int)provider.Type}&region={Uri.EscapeDataString(show.Region)}&surface={surface}";

    /// <summary>
    /// How a where-to-watch link is marked for search engines: "sponsored" while clicks can go through an affiliate program.
    /// </summary>
    public static string Rel(bool tracked) => tracked ? "noopener noreferrer nofollow sponsored" : "noopener noreferrer nofollow";

    public static string Label(WatchProvider provider) => provider.Link switch
    {
        WatchLink.Title => $"▶ Watch on {provider.ProviderName}",
        WatchLink.Search => $"Find it on {provider.ProviderName}",
        _ => provider.ProviderName
    };
}
