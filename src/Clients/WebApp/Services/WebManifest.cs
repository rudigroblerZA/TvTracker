using System.Text.Json.Serialization;
using TvTracker.UI.Services;

namespace WebApp.Services;

/// <summary>
/// What makes the site one a phone or computer can install (<c>/manifest.webmanifest</c>), under the app's own name. An
/// iPhone or iPad has push only for a site added to its Home Screen this way. The icons are the phone app's picture.
/// </summary>
public sealed record WebManifest(string Name)
{
    public string ShortName => Name;

    // What tells one installed app from another: kept as it is, or a copy already installed becomes a second app.
    public string Id => "/";

    public string StartUrl => "/";

    public string Scope => "/";

    public string Display => "standalone";

    /// <summary>
    /// Behind the icon while the app opens: the icon's own ground.
    /// </summary>
    public string BackgroundColor => "#15162A";

    public IReadOnlyList<Icon> Icons { get; } =
    [
        new("/icon-192.png", "192x192"),
        new("/icon-512.png", "512x512"),
        // For a device that cuts icons to a shape of its own: the picture is inside the part none of them cut.
        new("/icon-maskable-512.png", "512x512", "maskable")
    ];

    public sealed record Icon(string Src, string Sizes, string Purpose = "any")
    {
        public string Type => "image/png";
    }

    public static void Map(IEndpointRouteBuilder app) =>
        // The name as the pages last read it, which is also what the page's title says. BrandingLoader can't be asked from
        // here: its client looks for a page's signed-in member.
        app.MapGet("/manifest.webmanifest", (Branding brand) =>
            Results.Json(new WebManifest(brand.AppName), ManifestJson.Default.WebManifest, "application/manifest+json"));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(WebManifest))]
internal sealed partial class ManifestJson : JsonSerializerContext;
