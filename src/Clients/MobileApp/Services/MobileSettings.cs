using System.Reflection;

namespace TvTracker.Mobile.Services;

/// <summary>
/// Where the app finds the backend, fixed when it is built.
/// <list type="bullet">
/// <item><b>A release</b> names the deployment's host (<c>-p:TvTrackerPublicHost=tv.example.com</c>, the
/// <c>PUBLIC_HOST</c> of scripts/deploy.sh): the site is <c>https://HOST/</c>, the gateway <c>https://HOST/api/</c> and
/// sign-in <c>https://HOST/realms/tvtracker</c>. Nothing goes over plain http.</item>
/// <item><b>A development build</b> names none and talks to the AppHost on this machine, which the Android emulator
/// reaches on 10.0.2.2. A physical phone on the same network reaches it by the machine's LAN address:
/// <c>-p:TvTrackerLocalHost=192.168.1.20</c> (and add that address to the Keycloak client's redirect settings if it
/// changes the issuer). That is still plain http on the AppHost's ports; TvTrackerPublicHost is only for a
/// deployment, which serves https and the gateway under /api.</item>
/// </list>
/// </summary>
public static class MobileSettings
{
    private static readonly IReadOnlyDictionary<string, string> Built = typeof(MobileSettings).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Where(a => a.Key.StartsWith("TvTracker.", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(a.Value))
        .ToDictionary(a => a.Key, a => a.Value!.Trim());

    /// <summary>
    /// The deployment's host, or null in a development build. Only ever what the build named
    /// (<c>TvTrackerPublicHost</c>, MobileApp.csproj): a host written here would get every build's sign-ins and tokens,
    /// whichever deployment it was built for.
    /// </summary>
    private static string? PublicHost => Built.GetValueOrDefault("TvTracker.PublicHost");

    /// <summary>
    /// This machine, as the device reaches it: the address built in for a physical phone, or the emulator's.
    /// </summary>
    private static string LocalHost => Built.GetValueOrDefault("TvTracker.LocalHost")
        ?? (DeviceInfo.Platform == DevicePlatform.Android ? "10.0.2.2" : "localhost");

    /// <summary>
    /// The Firebase project that gives this build its push tokens (<c>-p:TvTrackerFirebaseAppId=...</c> and its three
    /// companions, MobileApp.csproj), or null when any of the four is missing: the app then doesn't offer push.
    /// </summary>
    public static FirebaseSettings? Firebase { get; } =
        Built.GetValueOrDefault("TvTracker.FirebaseAppId") is { } app && Built.GetValueOrDefault("TvTracker.FirebaseApiKey") is { } key
        && Built.GetValueOrDefault("TvTracker.FirebaseProjectId") is { } project && Built.GetValueOrDefault("TvTracker.FirebaseSenderId") is { } sender
            ? new(app, key, project, sender)
            : null;

    /// <summary>
    /// Whether this build talks to a deployment (over https) and not to this machine, whatever its configuration. The
    /// same question MobileApp.csproj answers with LOCAL_BACKEND, for what has to be decided when it is built.
    /// </summary>
    public static bool TalksToDeployment => PublicHost is not null;

    /// <summary>
    /// The app's name in the UI (white label), built in with the home-screen name: <c>-p:TvTrackerAppName=...</c>
    /// sets both (MobileApp.csproj). An admin's name in Settings still goes on top once the app has read it.
    /// </summary>
    public static string AppName => Built.GetValueOrDefault("TvTracker.AppName") ?? UI.Services.Branding.DefaultAppName;

    /// <summary>
    /// Where the backend's catalog comes from (its <c>Catalog:Provider</c>: "tvmaze", "wikidata", "tvdb" or "mock"), for
    /// the credit the source's licence requires in the footer and what the terms and privacy pages name. The web app
    /// reads it from configuration; a phone build can't, so it is built in (<c>-p:TvTrackerCatalogSource=...</c>).
    /// </summary>
    public static string CatalogSource => Built.GetValueOrDefault("TvTracker.CatalogSource") ?? "tvmaze";

    /// <summary>
    /// The mobile gateway: the deployment's, or the Mobile BFF's "http" launch profile (port 5110).
    /// </summary>
    public static Uri BffAddress => PublicHost is { } host ? new($"https://{host}/api/") : new($"http://{LocalHost}:5110/");

    /// <summary>
    /// The web app, for links others open, such as a list's link. In development it's this machine's ("http" launch
    /// profile, port 5120), so a link only opens on it.
    /// </summary>
    public static Uri WebAddress => PublicHost is { } host ? new($"https://{host}/") : new($"http://{LocalHost}:5120/");

    /// <summary>
    /// The Keycloak realm: the deployment's, or the AppHost's (fixed host port 8080).
    /// </summary>
    public static string Authority => PublicHost is { } host ? $"https://{host}/realms/tvtracker" : $"http://{LocalHost}:8080/realms/tvtracker";

    public const string ClientId = "tvtracker-mobile";

    /// <summary>
    /// The site's page for a phone's sign-in: the same path as WebApp's AndroidAppLinks and the redirect Identity.API
    /// allows in Keycloak.
    /// </summary>
    public const string SignedInPath = "/app/signed-in";

    private const string SchemeRedirect = "tvtracker://callback";

    /// <summary>
    /// Where Keycloak sends a sign-in back to. Any app can say it opens tvtracker:// links, so the site's own address
    /// is used where Android vouches that only this app gets it: asked each time, since a phone verifies a site a
    /// while after the install. Everywhere else (older Android, no certificate on the site yet, a TV, which signs in
    /// inside the app, iOS) it is the app's scheme, and PKCE makes a code another app caught useless to it.
    /// </summary>
    public static string RedirectUri => SiteIsVerified() ? new Uri(WebAddress, SignedInPath).AbsoluteUri : SchemeRedirect;

    private static bool SiteIsVerified()
    {
#if ANDROID
        if (PublicHost is not { } host || MobilePlatformServices.IsTv || !OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            return false;
        }
        try
        {
            var context = Android.App.Application.Context;
            var links = context.GetSystemService(Java.Lang.Class.FromType(typeof(Android.Content.PM.Verify.Domain.DomainVerificationManager)))
                as Android.Content.PM.Verify.Domain.DomainVerificationManager;
            // Someone can turn the app's links off in the phone's settings: the redirect would then stay in the browser.
            return links?.GetDomainVerificationUserState(context.PackageName!) is { IsLinkHandlingAllowed: true } state
                && state.HostToStateMap.TryGetValue(host.ToLowerInvariant(), out var verified)
                && verified.IntValue() == (int)Android.Content.PM.Verify.Domain.DomainState.Verified;
        }
        catch (Exception)
        {
            // A phone whose verification service doesn't answer still signs in.
            return false;
        }
#else
        return false;
#endif
    }
}

/// <summary>
/// A Firebase project as an Android app names it: the four values google-services.json calls <c>mobilesdk_app_id</c>,
/// <c>current_key</c>, <c>project_id</c> and <c>project_number</c>.
/// </summary>
public sealed record FirebaseSettings(string AppId, string ApiKey, string ProjectId, string SenderId);
