using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace WebApp.Services;

/// <summary>
/// What lets the Android app open this site's own links, and take its sign-in back at an address no other app can claim.
/// <list type="bullet">
/// <item><b><c>/.well-known/assetlinks.json</c></b> names the app and the certificates it is signed with
/// (<c>AndroidApp:Package</c>, <c>AndroidApp:Certificates</c>: SHA-256 fingerprints, separated by commas). Android reads
/// it when the app is installed. Without a certificate there is no such page, and the app goes on as it did.</item>
/// <item><b><see cref="SignedInPath"/></b> is where Keycloak sends a phone's sign-in. The app takes that address before
/// the browser loads it; a browser that loads it all the same gets a button that hands it to the app by its package
/// name, so no other app is offered it.</item>
/// </list>
/// </summary>
public sealed partial record AndroidAppLinks(string Package, IReadOnlyList<string> Certificates)
{
    /// <summary>
    /// The same path as the app's (MobileSettings.SignedInPath) and the one Identity.API lets Keycloak redirect to.
    /// </summary>
    public const string SignedInPath = "/app/signed-in";

    public static AndroidAppLinks From(IConfiguration configuration) => new(
        configuration["AndroidApp:Package"] is { Length: > 0 } package ? package : "com.tvtracker.mobile",
        [.. (configuration["AndroidApp:Certificates"] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToUpperInvariant())]);

    /// <summary>
    /// The certificates that aren't SHA-256 fingerprints as Play Console and keytool write them (a SHA-1 one, say).
    /// </summary>
    public IEnumerable<string> Malformed => Certificates.Where(c => !Fingerprint().IsMatch(c));

    /// <summary>
    /// The statement Android looks for, or null when no usable certificate is set.
    /// </summary>
    public object? Statement()
    {
        var usable = Certificates.Where(c => Fingerprint().IsMatch(c)).ToArray();
        return usable.Length == 0 ? null : new[]
        {
            new Dictionary<string, object>
            {
                ["relation"] = new[] { "delegate_permission/common.handle_all_urls" },
                ["target"] = new Dictionary<string, object>
                {
                    ["namespace"] = "android_app",
                    ["package_name"] = Package,
                    ["sha256_cert_fingerprints"] = usable
                }
            }
        };
    }

    /// <summary>
    /// The page a browser shows at <see cref="SignedInPath"/>, with <paramref name="query"/> as it came (percent-encoded).
    /// </summary>
    public string SignedInPage(string host, string query)
    {
        var intent = $"intent://{host}{SignedInPath}{query}#Intent;scheme=https;package={Package};end";
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Back to the app</title>
            <style>
            body { margin: 0; min-height: 100vh; display: grid; place-content: center; gap: 1rem; padding: 1.5rem; text-align: center;
                   font: 1.1rem/1.5 system-ui, sans-serif; background: #15162A; color: #fff; }
            h1, p { margin: 0; }
            h1 { font-size: 1.5rem; }
            a { justify-self: center; padding: .8rem 1.6rem; border-radius: .6rem; background: #fff; color: #15162A; font-weight: 600; text-decoration: none; }
            </style>
            </head>
            <body>
            <h1>Back to the app</h1>
            <p>Your browser didn't switch to the app by itself.</p>
            <a href="{{HtmlEncoder.Default.Encode(intent)}}">Open the app</a>
            </body>
            </html>
            """;
    }

    public static void Map(WebApplication app)
    {
        var links = From(app.Configuration);
        foreach (var certificate in links.Malformed)
        {
            NotAFingerprint(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<AndroidAppLinks>(), certificate);
        }
        var statement = links.Statement();
        app.MapGet("/.well-known/assetlinks.json", () => statement is null ? Results.NotFound() : Results.Json(statement));

        app.MapGet(SignedInPath, (HttpContext http) =>
        {
            // The address holds the sign-in's one-time code: not kept, and not told to anyone.
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
            return Results.Content(links.SignedInPage(http.Request.Host.Value ?? "", http.Request.QueryString.Value ?? ""), "text/html; charset=utf-8");
        });
    }

    [GeneratedRegex("^[0-9A-F]{2}(:[0-9A-F]{2}){31}$")]
    private static partial Regex Fingerprint();

    [LoggerMessage(Level = LogLevel.Warning, Message = "AndroidApp:Certificates has {Certificate}, which isn't a SHA-256 fingerprint (32 pairs of hex digits with colons between); it is left out")]
    private static partial void NotAFingerprint(ILogger logger, string certificate);
}
