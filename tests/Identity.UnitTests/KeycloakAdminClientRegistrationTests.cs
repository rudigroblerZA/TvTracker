using System.Net;
using Identity.API.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Identity.UnitTests.FakeKeycloak;

namespace Identity.UnitTests;

/// <summary>
/// The Keycloak client as the service has it, with the retries every client is given (AddServiceDefaults).
/// </summary>
public sealed class KeycloakAdminClientRegistrationTests
{
    private const string Users = $"{Realm}/users";

    [Fact]
    public async Task An_account_whose_creation_got_no_answer_is_not_created_again()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{ "attributes": { "tvtracker.adminAccount": "gone" } }""")
            .On(HttpMethod.Get, $"{Users}?username=admin&exact=true", "[]")
            // It was made, and the answer lost on the way: asked again, Keycloak has the name.
            .On(HttpMethod.Post, Users, status: HttpStatusCode.BadGateway)
            .On(HttpMethod.Post, Users, status: HttpStatusCode.Conflict);
        await using var app = App(keycloak);

        await Assert.ThrowsAsync<HttpRequestException>(() => app.Services.GetRequiredService<KeycloakAdminClient>()
            .EnsureAdminAccountAsync("admin", "password", "admin@example.com", "App", "Admin", Ct));

        Assert.Single(keycloak.Calls, c => c == $"POST {Users}");
        // The old record stays off, so the next attempt takes the new account over and doesn't switch it off.
        Assert.DoesNotContain("adminAccount", keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task What_can_be_done_twice_is_tried_again()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Delete, $"{Users}/user-1", status: HttpStatusCode.BadGateway)
            .On(HttpMethod.Delete, $"{Users}/user-1", status: HttpStatusCode.NoContent);
        await using var app = App(keycloak);

        await app.Services.GetRequiredService<KeycloakAdminClient>().DeleteUserAsync("user-1", Ct);

        Assert.Equal([$"DELETE {Users}/user-1", $"DELETE {Users}/user-1"], keycloak.Calls);
    }

    private static WebApplication App(FakeKeycloak keycloak)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddConfiguration(Configuration(("Keycloak:AdminUsername", "admin"), ("Keycloak:AdminPassword", "admin")));
        builder.AddServiceDefaults();
        builder.Services.AddHttpClient<KeycloakAdminClient>().ConfigurePrimaryHttpMessageHandler(() => keycloak);
        return builder.Build();
    }
}
