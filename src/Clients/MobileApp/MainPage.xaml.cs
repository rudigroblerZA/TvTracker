using Microsoft.AspNetCore.Components;
using TvTracker.Mobile.Services;

namespace TvTracker.Mobile;

public partial class MainPage : ContentPage
{
    private readonly DeepLinkService _deepLinks;

    public MainPage()
    {
        InitializeComponent();

        _deepLinks = IPlatformApplication.Current!.Services.GetRequiredService<DeepLinkService>();
        _deepLinks.LinkReceived += Navigate;

        blazorWebView.BlazorWebViewInitialized += (_, _) =>
        {
            if (_deepLinks.TakePending() is { } path)
            {
                Navigate(path);
            }
        };
    }

#if ANDROID
    /// <summary>
    /// Back (the phone's, or a TV remote's) goes back a page while there is one to go back to, and only then leaves
    /// the app. The web view does this itself when it is handed the key; newer Android hands Back to the app instead,
    /// so the page asks the web view.
    /// </summary>
    protected override bool OnBackButtonPressed()
    {
        if (blazorWebView.Handler?.PlatformView is global::Android.Webkit.WebView web && web.CanGoBack())
        {
            web.GoBack();
            return true;
        }
        return base.OnBackButtonPressed();
    }
#endif

    /// <summary>
    /// Navigates the Blazor UI, e.g. to "/shows/{id}" from a tvtracker://shows/{id} link.
    /// </summary>
    private void Navigate(string path) =>
        MainThread.BeginInvokeOnMainThread(async () =>
            await blazorWebView.TryDispatchAsync(sp => sp.GetRequiredService<NavigationManager>().NavigateTo(path)));
}
