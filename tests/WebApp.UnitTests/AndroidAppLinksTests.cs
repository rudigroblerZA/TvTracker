using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WebApp.Services;

namespace WebApp.UnitTests;

/// <summary>
/// What an Android phone reads to open the site's links in the app, and the page its sign-in comes back to.
/// </summary>
public sealed class AndroidAppLinksTests
{
    private static readonly string Fingerprint = string.Join(':', Enumerable.Repeat("aB", 32));

    [Fact]
    public async Task The_site_names_the_app_and_its_certificates()
    {
        await using var site = await SiteAsync(("AndroidApp:Package", "com.example.tv"), ("AndroidApp:Certificates", $" {Fingerprint}, 12:34 "));

        using var response = await site.Client.GetAsync("/.well-known/assetlinks.json", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        // In capitals, as Android compares it, and without the one that isn't a SHA-256 fingerprint.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""
            [{
              "relation": ["delegate_permission/common.handle_all_urls"],
              "target": { "namespace": "android_app", "package_name": "com.example.tv", "sha256_cert_fingerprints": ["{{Fingerprint.ToUpperInvariant()}}"] }
            }]
            """), JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12:34")]
    public async Task Without_a_usable_certificate_there_is_nothing_to_read(string certificates)
    {
        await using var site = await SiteAsync(("AndroidApp:Certificates", certificates));

        using var response = await site.Client.GetAsync("/.well-known/assetlinks.json", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_sign_in_the_browser_kept_is_handed_to_this_app_and_no_other()
    {
        await using var site = await SiteAsync();

        using var response = await site.Client.GetAsync("/app/signed-in?code=a%22b&state=s", Ct);

        var page = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"href=\"intent://{site.Client.BaseAddress!.Authority}/app/signed-in?code=a%22b&amp;state=s#Intent;scheme=https;package=com.tvtracker.mobile;end\"", page);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public void Nothing_in_the_address_gets_out_of_the_link()
    {
        var page = new AndroidAppLinks("com.example.tv", []).SignedInPage("tv.example.com", "?code=\"><script>alert(1)</script>");

        Assert.DoesNotContain("<script", page);
    }

    [Theory]
    // Neither the phone app nor the AppHost can share the web app's constant, so their source is read.
    [InlineData("MobileSettings.cs", $"SignedInPath = \"{AndroidAppLinks.SignedInPath}\"")]
    [InlineData("AppHostDeployment.cs", $"https://{{publicHost}}{AndroidAppLinks.SignedInPath}")]
    public void The_app_and_the_realm_name_the_same_page(string file, string expected) =>
        Assert.Contains(expected, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sources", file)));

    private static async Task<Site> SiteAsync(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        foreach (var (key, value) in settings)
        {
            builder.Configuration[key] = value;
        }
        var app = builder.Build();
        AndroidAppLinks.Map(app);
        await app.StartAsync(Ct);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new Site(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private sealed record Site(WebApplication App, HttpClient Client) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }
}
