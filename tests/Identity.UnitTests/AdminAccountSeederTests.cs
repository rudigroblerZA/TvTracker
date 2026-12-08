using Identity.API.Services;
using Microsoft.Extensions.Logging.Abstractions;
using static Identity.UnitTests.FakeKeycloak;

namespace Identity.UnitTests;

/// <summary>
/// The app's admin account, made sure of in Keycloak as the service starts (<see cref="FakeKeycloak"/>).
/// </summary>
public class AdminAccountSeederTests
{
    private const string Lookup = $"{Realm}/users?username=site-admin&exact=true";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RunAsync(FakeKeycloak keycloak, params (string Key, string? Value)[] settings)
    {
        using var seeder = new AdminAccountSeeder(keycloak.Client(settings), Configuration(settings), NullLogger<AdminAccountSeeder>.Instance);
        await seeder.StartAsync(Ct);
        await seeder.ExecuteTask!;
    }

    [Theory]
    [InlineData(null, "password")]
    [InlineData("site-admin", null)]
    [InlineData("site-admin", "")]
    public async Task Without_a_username_and_a_password_in_configuration_Keycloak_is_left_alone(string? username, string? password)
    {
        var keycloak = new FakeKeycloak();

        await RunAsync(keycloak, ("Admin:Account:Username", username), ("Admin:Account:Password", password));

        Assert.Empty(keycloak.Requests);
    }

    [Fact]
    public async Task The_configured_admin_is_created_when_the_realm_has_no_such_user()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Lookup, "[]");

        await RunAsync(keycloak, ("Admin:Account:Username", "site-admin"), ("Admin:Account:Password", "from-the-apphost"));

        AssertJson("""
            {
              "username": "site-admin", "email": "site-admin@example.com", "firstName": "App", "lastName": "Admin", "enabled": true, "emailVerified": true,
              "credentials": [{ "type": "password", "value": "from-the-apphost", "temporary": false }]
            }
            """, keycloak.Single(HttpMethod.Post, $"{Realm}/users").Body);
    }

    [Fact]
    public async Task An_admin_the_realm_already_has_gets_the_configured_password_on_every_start()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Lookup, """[{"id":"admin-id"}]""");

        await RunAsync(keycloak, ("Admin:Account:Username", "site-admin"), ("Admin:Account:Password", "from-the-apphost"));
        await RunAsync(keycloak, ("Admin:Account:Username", "site-admin"), ("Admin:Account:Password", "from-the-apphost"));

        Assert.Equal(2, keycloak.Calls.Count(c => c == $"PUT {Realm}/users/admin-id/reset-password"));
        Assert.DoesNotContain(keycloak.Requests, r => r.Method == "POST" && r.Url == $"{Realm}/users");
    }
}
