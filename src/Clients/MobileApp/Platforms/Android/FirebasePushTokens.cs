using Android.Gms.Extensions;
using Firebase;
using Firebase.Messaging;
using TvTracker.Mobile.Services;
using TvTracker.UI.Services;

namespace TvTracker.Mobile;

/// <summary>
/// The device's Firebase Cloud Messaging token, which Social.API hands to Azure Notification Hubs. The Firebase
/// project comes from the build (<see cref="MobileSettings.Firebase"/>) and not from a google-services.json, so one
/// source tree builds any deployment's app and a build without a project still compiles: it just doesn't offer push.
/// What arrives while the app is closed is shown by Firebase itself, and while it is open by <see cref="PushService"/>;
/// tapping either opens the page it names (MauiProgram's <c>LinkOf</c>).
/// </summary>
public sealed class FirebasePushTokens : IPushTokenProvider
{
    /// <summary>
    /// A TV has nowhere to show a notification, so it isn't offered there.
    /// </summary>
    public bool IsConfigured => MobileSettings.Firebase is not null && !MobilePlatformServices.IsTv;

    /// <summary>
    /// Starts Firebase for the build's project, once. Called as the process starts (MainApplication), because the
    /// process is also started by a message arriving, when nobody has opened the settings page.
    /// </summary>
    public static bool Start(Android.Content.Context context)
    {
        if (MobileSettings.Firebase is not { } project)
        {
            return false;
        }
        if (FirebaseApp.GetApps(context).Count == 0)
        {
            FirebaseApp.InitializeApp(context, new FirebaseOptions.Builder()
                .SetApplicationId(project.AppId)
                .SetApiKey(project.ApiKey)
                .SetProjectId(project.ProjectId)
                .SetGcmSenderId(project.SenderId)
                .Build());
        }
        return true;
    }

    public async Task<string?> GetTokenAsync()
    {
        try
        {
            return Start(Android.App.Application.Context)
                ? (await FirebaseMessaging.Instance.GetToken().AsAsync<Java.Lang.String>())?.ToString()
                : null;
        }
        catch (Java.Lang.Exception)
        {
            // No Google Play services on the device, no network, or a project Firebase doesn't know: no token, so the
            // settings page says push couldn't be turned on.
            return null;
        }
    }

    public async Task<bool> ForgetTokenAsync()
    {
        try
        {
            if (Start(Android.App.Application.Context))
            {
                await FirebaseMessaging.Instance.DeleteToken().AsAsync<Java.Lang.Object>();
            }
            return true;
        }
        catch (Java.Lang.Exception)
        {
            // No network: the token lives on at Firebase, and is given up once there is one.
            return false;
        }
    }
}
