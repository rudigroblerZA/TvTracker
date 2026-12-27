using System.Net;
using TvTracker.Tests;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// The phone app giving its offline refresh token up at Keycloak as it signs out (<see cref="RefreshTokenRevocation"/>),
/// and the phone app's backend being the one its build named and no other.
/// </summary>
public sealed class RefreshTokenRevocationTests
{
    private const string Authority = "https://tv.example.com/realms/tvtracker";

    [Fact]
    public async Task Signing_out_revokes_the_refresh_token_at_the_realm_for_the_public_client()
    {
        var http = new StandInHttp(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = http.CreateClient("");

        var revoked = await RefreshTokenRevocation.RevokeAsync(client, Authority, "tvtracker-mobile", "offline token+/=", TimeSpan.FromSeconds(30));

        Assert.True(revoked);
        var asked = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, asked.Method);
        Assert.Equal("https://tv.example.com/realms/tvtracker/protocol/openid-connect/revoke", asked.Url.AbsoluteUri);
        var form = asked.Body.Split('&').Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
        Assert.Equal("tvtracker-mobile", form["client_id"]);
        Assert.Equal("offline token+/=", form["token"]);
        Assert.Equal("refresh_token", form["token_type_hint"]);
    }

    [Fact]
    public void The_endpoint_is_the_realms_whether_or_not_its_address_ends_in_a_slash() =>
        Assert.Equal(RefreshTokenRevocation.Endpoint(Authority), RefreshTokenRevocation.Endpoint(Authority + "/"));

    [Fact]
    public async Task Signing_out_without_a_connection_is_not_stopped_by_it()
    {
        var http = new StandInHttp(_ => throw new HttpRequestException("No route to host."));
        using var client = http.CreateClient("");

        Assert.False(await RefreshTokenRevocation.RevokeAsync(client, Authority, "tvtracker-mobile", "token", TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_refusal_is_not_an_error()
    {
        var http = new StandInHttp(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        using var client = http.CreateClient("");

        Assert.False(await RefreshTokenRevocation.RevokeAsync(client, Authority, "tvtracker-mobile", "token", TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_sign_in_server_that_does_not_answer_is_waited_for_only_so_long()
    {
        using var client = new HttpClient(new NeverAnswers());

        var revoking = RefreshTokenRevocation.RevokeAsync(client, Authority, "tvtracker-mobile", "token", TimeSpan.FromMilliseconds(100));

        Assert.False(await revoking.WaitAsync(TimeSpan.FromSeconds(30), Ct));
    }

    // The phone app can't be built or run by the tests (it needs the Android SDK), so these two read its source.

    [Fact]
    public void The_phone_app_takes_its_host_from_the_build_and_names_none_itself()
    {
        var settings = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MobileApp", "MobileSettings.cs"));

        Assert.Contains("PublicHost => Built.GetValueOrDefault(\"TvTracker.PublicHost\");", settings);
        // A host written into the source would get the sign-ins and tokens of a build made for another deployment.
        Assert.DoesNotContain("azure.com", settings, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PublicHost => \"", settings);
    }

    [Fact]
    public void A_release_of_the_phone_app_must_name_its_host()
    {
        var project = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MobileApp", "MobileApp.csproj"));

        Assert.Contains("<AssemblyMetadata Include=\"TvTracker.PublicHost\" Value=\"$(TvTrackerPublicHost)\" />", project);
        Assert.Contains("<Target Name=\"RequirePublicHostForRelease\" BeforeTargets=\"CoreCompile\" Condition=\"'$(Configuration)' == 'Release' and '$(TvTrackerPublicHost.Trim())' == ''", project);
        // The project itself names no host: only the build's property, or the developer's own MobileApp.local.props.
        Assert.DoesNotContain("<TvTrackerPublicHost", project);
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
