using Android.App;
using Android.Content;
using Android.Content.PM;

namespace TvTracker.Mobile;

// tvtracker://shows/{id} opens the show in the app (handled in MauiProgram's lifecycle events).
// The leanback filter puts the app on an Android TV's home screen; a phone's launcher ignores it.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, Exported = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(new[] { Intent.ActionMain }, Categories = new[] { Intent.CategoryLeanbackLauncher })]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "tvtracker", DataHost = "shows")]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "tvtracker", DataHost = "episodes")]
#if !LOCAL_BACKEND
// The deployment's own links (https://HOST/shows/5), once Android has checked with the site that they are this app's
// (WebApp's AndroidAppLinks). Only pages people share or are sent. Left to the browser: /match, whose picture
// (/match/{token}/card.png) the app itself opens there and a path here can't leave out, and what the browser has to
// answer (/go, /ops, /account, /realms). The same list as DeepLinks.SitePaths, which has the last word.
[IntentFilter(new[] { Intent.ActionView }, AutoVerify = true,
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "https", DataHost = "${tvtrackerHost}",
    DataPathPrefixes = new[] { "/shows/", "/episodes/", "/people/", "/lists/", "/l/", "/users/", "/groups/", "/universes/", "/invite/", "/family/join/" })]
#endif
public class MainActivity : MauiAppCompatActivity
{
}

/// <summary>
/// Receives the Keycloak sign-in redirect for WebAuthenticator: https://HOST/app/signed-in where Android has verified the
/// site as this app's, which no other app can take, else tvtracker://callback (<see cref="Services.MobileSettings.RedirectUri"/>).
/// </summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "tvtracker", DataHost = "callback")]
#if !LOCAL_BACKEND
[IntentFilter(new[] { Intent.ActionView }, AutoVerify = true,
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "https", DataHost = "${tvtrackerHost}", DataPath = TvTracker.UI.Services.DeepLinks.SignedInPath)]
#endif
public class WebAuthenticationCallbackActivity : WebAuthenticatorCallbackActivity
{
}
