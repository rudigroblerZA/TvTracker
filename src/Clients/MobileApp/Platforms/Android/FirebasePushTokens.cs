using Android.Gms.Extensions;
using Firebase;
using Firebase.Messaging;
using TvTracker.Mobile.Services;

namespace TvTracker.Mobile;

/// <summary>
/// The device's Firebase Cloud Messaging token, which Notifications.API hands to Azure Notification Hubs. The Firebase
/// project comes from the build (<see cref="MobileSettings.Firebase"/>) and not from a google-services.json, so one
/// source tree builds any deployment's app and a build without a project still compiles: it just doesn't offer push.
/// What arrives while the app is closed is shown by Firebase's own service; tapping it opens the page it names
/// (MauiProgram's <c>LinkOf</c>).
/// </summary>
public sealed class FirebasePushTokens : IPushTokenProvider
{
    /// <summary>
    /// A TV has nowhere to show a notification, so it isn't offered there.
    /// </summary>
    public bool IsConfigured => MobileSettings.Firebase is not null && !MobilePlatformServices.IsTv;

    public async Task<string?> GetTokenAsync()
    {
        if (MobileSettings.Firebase is not { } project)
        {
            return null;
        }
        try
        {
            var context = Android.App.Application.Context;
            if (FirebaseApp.GetApps(context).Count == 0)
            {
                FirebaseApp.InitializeApp(context, new FirebaseOptions.Builder()
                    .SetApplicationId(project.AppId)
                    .SetApiKey(project.ApiKey)
                    .SetProjectId(project.ProjectId)
                    .SetGcmSenderId(project.SenderId)
                    .Build());
            }
            return (await FirebaseMessaging.Instance.GetToken().AsAsync<Java.Lang.String>())?.ToString();
        }
        catch (Java.Lang.Exception)
        {
            // No Google Play services on the device, no network, or a project Firebase doesn't know: no token, so the
            // settings page says push couldn't be turned on.
            return null;
        }
    }
}
