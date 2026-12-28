using Microsoft.AspNetCore.Components.Authorization;
// For AddDebug, in debug builds only: an analyser that looks at a release build sees it as unused.
#if DEBUG
using Microsoft.Extensions.Logging;
#endif
using Microsoft.Maui.LifecycleEvents;
using OpenFeature;
using OpenFeature.Providers.Ofrep.DependencyInjection;
using TvTracker.Mobile.Services;
using TvTracker.UI.Services;

namespace TvTracker.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.ConfigureLifecycleEvents(events =>
        {
#if ANDROID
            events.AddAndroid(android => android
                .OnCreate((activity, saved) => HandleDeepLink(OpenedBefore(activity.Intent, saved) ? null : LinkOf(activity.Intent)))
                .OnNewIntent((_, intent) => HandleDeepLink(LinkOf(intent)))
                // Opened again, perhaps days after it started: push says once a day that this phone is in use.
                .OnResume(activity => { _ = _push?.RefreshAsync(); }));
#elif IOS || MACCATALYST
            events.AddiOS(ios => ios.OpenUrl((_, url, _) =>
            {
                HandleDeepLink(url?.AbsoluteString);
                return true;
            }));
#endif
        });

        builder.Services.AddMauiBlazorWebView();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        // Every API call goes through the Mobile BFF, e.g. {bff}/catalog/api/v1/shows.
        var bff = MobileSettings.BffAddress;
        // One for the whole app, ahead of the UI's own per-scope one: the background sync reports through it.
        builder.Services.AddSingleton<ConnectionState>();
        builder.Services.AddTvTrackerUi(name => new Uri(bff, $"{name}/"), MobileSettings.AppName, catalogSource: MobileSettings.CatalogSource,
            // The store's two numbers: the version people see and the build number uploads are ordered by.
            build: new BuildInfo(AppInfo.Current.VersionString, AppInfo.Current.BuildString));

        // Feature flags: flagd's OFREP API, proxied by the BFF ({bff}/features/ofrep/v1/...).
        builder.Services.AddOpenFeature(openFeature =>
            openFeature.AddOfrepProvider(options => options.BaseUrl = new Uri(bff, "features/").ToString()));

        // Sign-in and tokens
        builder.Services.AddAuthorizationCore();
        builder.Services.AddSingleton<MobileAuthService>();
        builder.Services.AddSingleton<MobileAuthStateProvider>();
        builder.Services.AddSingleton<AuthenticationStateProvider>(sp => sp.GetRequiredService<MobileAuthStateProvider>());
        builder.Services.AddSingleton<IAccessTokenProvider, MobileAccessTokenProvider>();
        builder.Services.AddSingleton<IAuthActions, MobileAuthActions>();

        // Offline cache and queued changes
        builder.Services.AddSingleton<SqliteOfflineStore>();
        builder.Services.AddSingleton<IOfflineStore>(sp => sp.GetRequiredService<SqliteOfflineStore>());
        builder.Services.AddSingleton<OfflineSyncService>();

        // Platform features
#if ANDROID
        builder.Services.AddSingleton<IPushTokenProvider, FirebasePushTokens>();
#else
        builder.Services.AddSingleton<IPushTokenProvider, NotConfiguredPushTokenProvider>();
#endif
        builder.Services.AddSingleton<IPushMemory, PushPreferences>();
        builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<PushDevice>(sp,
            DeviceInfo.Platform == Microsoft.Maui.Devices.DevicePlatform.Android ? UI.Models.DevicePlatform.Android : UI.Models.DevicePlatform.iOS));
        builder.Services.AddScoped<IPlatformServices, MobilePlatformServices>();
        // The store this build is for: Google Play, the App Store or the Microsoft Store (Services/Billing).
        builder.Services.AddSingleton<IBillingService, Services.Billing.BillingService>();
        builder.Services.AddSingleton<DeepLinkService>();

        var app = builder.Build();

        _deepLinks = app.Services.GetRequiredService<DeepLinkService>();
        app.Services.GetRequiredService<OfflineSyncService>().Start();
        // The push token may have changed since it was registered; nothing waits on this.
        var push = _push = app.Services.GetRequiredService<PushDevice>();
        _ = push.RefreshAsync();
        // Nor on this: a member who signed out without a connection left a token to give up.
        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess == NetworkAccess.Internet)
            {
                _ = push.RefreshAsync();
            }
        };

        // Clear cached personal data when the user signs out.
        var auth = app.Services.GetRequiredService<MobileAuthService>();
        var store = app.Services.GetRequiredService<SqliteOfflineStore>();
        auth.SigningOut = push.ForgetAsync;
        auth.SignedInChanged += async () =>
        {
            if ((await auth.GetUserAsync()).Identity?.IsAuthenticated != true)
            {
                await store.ClearAsync();
                app.Services.GetRequiredService<ConnectionState>().SetPending(0);
                // Already done when the member signed out; this is for a sign-in that ended by itself.
                await push.ForgetAsync();
            }
        };

        return app;
    }

    private static DeepLinkService? _deepLinks;
    private static PushDevice? _push;

#if ANDROID
    /// <summary>
    /// Whether the app is only coming back: Android hands it the intent it was first opened with when it is opened
    /// again from the recent apps, or made anew after being put away, and that link has been followed already.
    /// </summary>
    private static bool OpenedBefore(Android.Content.Intent? intent, Android.OS.Bundle? saved) =>
        saved is not null || intent?.Flags.HasFlag(Android.Content.ActivityFlags.LaunchedFromHistory) == true;

    /// <summary>
    /// The link an intent opens the app with: its own address (tvtracker://shows/5), or the page a tapped push
    /// notification names ("/groups/3", which Social.API sends as the message's <c>link</c>).
    /// </summary>
    private static string? LinkOf(Android.Content.Intent? intent) =>
        intent?.Data?.ToString() ?? DeepLinkService.FromPush(intent?.GetStringExtra("link"));
#endif

    private static void HandleDeepLink(string? url)
    {
        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            _deepLinks?.Handle(uri);
        }
    }
}
