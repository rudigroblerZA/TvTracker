using System.Net.Http.Headers;
using TvTracker.UI.Services;

namespace WebApp.Services;

/// <summary>
/// The ops dashboard for app admins, at /ops: Catalog.API's page and its figures, fetched with the signed-in admin's
/// token. The browser can't reach Catalog.API itself, and the page asks for its figures by relative address, so this
/// site answers at the three addresses it uses. The settings page's Admin section links here.
/// <list type="bullet">
/// <item><b>Who:</b> Catalog.API decides (the admin role in their token) and answers 404 to anyone else; that is passed on as it
/// is. Someone not signed in, or whose sign-in here has outlived their tokens, is sent to sign in and back.</item>
/// <item><b>The replay button</b> posts with the page's own header, which another site's page can't send, so a page
/// open in another tab can't press it for the admin.</item>
/// </list>
/// </summary>
public static class OpsDashboard
{
    private const string ReplayHeader = "X-Ops-Action";
    private const string SignIn = "/account/login?returnUrl=%2Fops";

    public static void MapOpsDashboard(this WebApplication app)
    {
        app.MapGet("/ops", (HttpContext http, IHttpClientFactory clients, ServerTokenStore tokens) =>
            http.User.Identity?.IsAuthenticated == true
                ? ForwardAsync(http, clients, tokens, HttpMethod.Get, "api/v1/ops/page", withoutToken: Results.Redirect(SignIn))
                : Task.FromResult(Results.Redirect(SignIn)));
        app.MapGet("/ops/stats", (HttpContext http, IHttpClientFactory clients, ServerTokenStore tokens) =>
            ForwardAsync(http, clients, tokens, HttpMethod.Get, "api/v1/ops/stats"));
        app.MapPost("/ops/dead-letters/replay", (HttpContext http, IHttpClientFactory clients, ServerTokenStore tokens) =>
            http.Request.Headers[ReplayHeader] == "replay"
                ? ForwardAsync(http, clients, tokens, HttpMethod.Post, "api/v1/ops/dead-letters/replay")
                : Task.FromResult(Results.BadRequest()));
    }

    /// <summary>
    /// Catalog.API's answer to the signed-in person, passed on: its status, and its body as it came. 404 when the
    /// catalog or Keycloak can't be reached; <paramref name="withoutToken"/> (404 unless given) when nobody is signed in or their
    /// tokens are gone (kept for a week unused, or the refresh was refused) while the cookie still stands.
    /// </summary>
    private static async Task<IResult> ForwardAsync(HttpContext http, IHttpClientFactory clients, ServerTokenStore tokens, HttpMethod method, string path,
        IResult? withoutToken = null)
    {
        string? token;
        try
        {
            token = await tokens.GetValidAccessTokenAsync(http.User, http.RequestAborted);
        }
        catch (HttpRequestException)
        {
            return Results.NotFound();
        }
        if (token is null)
        {
            return withoutToken ?? Results.NotFound();
        }
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await clients.CreateClient(ApiClients.Catalog).SendAsync(request, http.RequestAborted);
            var body = await response.Content.ReadAsByteArrayAsync(http.RequestAborted);
            // Never kept: the figures change, and what an admin sees mustn't be served to the next person.
            http.Response.Headers.CacheControl = "no-store";
            http.Response.StatusCode = (int)response.StatusCode;
            http.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            await http.Response.Body.WriteAsync(body, http.RequestAborted);
            return Results.Empty;
        }
        catch (HttpRequestException)
        {
            return Results.NotFound();
        }
    }
}
