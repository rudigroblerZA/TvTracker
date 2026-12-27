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

    private static async Task RunAsync(FakeKeycloak keycloak, params (string Key, string? Value)[] settings)
    {
        using var seeder = new AdminAccountSeeder(keycloak.Client(settings), Configuration(settings), NullLogger<AdminAccountSeeder>.Instance);
        await seeder.StartAsync(Ct);
        await seeder.ExecuteTask!;
    }

    /// <summary>
    /// What the AppHost gives: the admin's account, and Keycloak's own admin to record it with.
    /// </summary>
    private static readonly (string Key, string? Value)[] Deployed =
    [
        ("Admin:Account:Username", "site-admin"), ("Admin:Account:Password", "from-the-apphost"),
        ("Keycloak:AdminUsername", "admin"), ("Keycloak:AdminPassword", "secret")
    ];

    private static int IndexOf(FakeKeycloak keycloak, string call) => keycloak.Calls.ToList().IndexOf(call);

    /// <summary>
    /// The calls that changed something, in the order they were made.
    /// </summary>
    private static string[] Changes(FakeKeycloak keycloak) => [.. keycloak.Calls.Where(c => !c.StartsWith("GET ", StringComparison.Ordinal))];

    [Fact]
    public async Task On_a_realm_holding_registration_the_admin_is_created_and_recorded_before_anyone_can_register()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.registrationHeld":"true","frontendUrl":"https://id.example"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, """[{"id":"new-id","username":"site-admin"}]""");

        await RunAsync(keycloak, Deployed);

        var opened = keycloak.Single(HttpMethod.Put, Realm);
        Assert.Equal($"Bearer {MasterToken}", opened.Authorization);
        AssertJson("""
            { "registrationAllowed": true, "attributes": { "frontendUrl": "https://id.example", "tvtracker.adminAccount": "new-id" } }
            """, opened.Body);
        var created = IndexOf(keycloak, $"POST {Realm}/users");
        Assert.True(created >= 0 && created < IndexOf(keycloak, $"PUT {Realm}"), "Registration was opened before the admin account was created.");
    }

    [Fact]
    public async Task The_account_on_record_gets_the_configured_password_and_the_realm_is_left_as_it_is()
    {
        // Registration closed by hand, on a realm that isn't waiting for the admin: it stays closed.
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.adminAccount":"admin-id"} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"admin-id","username":"site-admin","email":"me@example.org"}]""");

        await RunAsync(keycloak, Deployed);

        AssertJson("""{ "type": "password", "value": "from-the-apphost", "temporary": false }""",
            keycloak.Single(HttpMethod.Put, $"{Realm}/users/admin-id/reset-password").Body);
        Assert.DoesNotContain(keycloak.Requests, r => r.Method != "GET" && r.Url is Realm or $"{Realm}/users" or $"{Realm}/users/admin-id");
    }

    [Fact]
    public async Task Somebody_elses_account_under_the_admins_name_is_switched_off_and_never_given_the_password()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.adminAccount":"admin-id","tvtracker.registrationHeld":"true"} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"squatter-id","username":"site-admin","email":"site-admin@example.com","firstName":"App","lastName":"Admin","enabled":true,"emailVerified":true}]""");

        await RunAsync(keycloak, Deployed);

        Assert.DoesNotContain(keycloak.Requests, r => r.Url.EndsWith("/reset-password", StringComparison.Ordinal));
        AssertJson("""
            { "id": "squatter-id", "username": "site-admin", "email": "site-admin@example.com", "firstName": "App", "lastName": "Admin", "enabled": false, "emailVerified": true }
            """, keycloak.Single(HttpMethod.Put, $"{Realm}/users/squatter-id").Body);
        keycloak.Single(HttpMethod.Post, $"{Realm}/users/squatter-id/logout");
        // Neither recorded as the app's, nor registration opened on the strength of it.
        Assert.DoesNotContain(keycloak.Requests, r => r.Method == "PUT" && r.Url == Realm);
    }

    [Fact]
    public async Task An_account_from_before_there_was_a_record_is_taken_over_with_nothing_left_to_its_earlier_holder()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":true,"attributes":{"tvtracker.mailAccount":"true"} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"old-id","username":"site-admin","email":"mallory@example.net","emailVerified":false,"enabled":true,"requiredActions":["CONFIGURE_TOTP"]}]""")
            .On(HttpMethod.Get, $"{Realm}/users/old-id/credentials", """[{"id":"c-password","type":"password"},{"id":"c-otp","type":"otp"},{"id":"c-passkey","type":"webauthn-passwordless"}]""")
            .On(HttpMethod.Get, $"{Realm}/users/old-id/federated-identity", """[{"identityProvider":"google","userId":"1"}]""");

        await RunAsync(keycloak, Deployed);

        AssertJson("""
            { "id": "old-id", "username": "site-admin", "email": "site-admin@example.com", "emailVerified": true, "enabled": true, "requiredActions": [] }
            """, keycloak.Single(HttpMethod.Put, $"{Realm}/users/old-id").Body);
        keycloak.Single(HttpMethod.Delete, $"{Realm}/users/old-id/credentials/c-otp");
        keycloak.Single(HttpMethod.Delete, $"{Realm}/users/old-id/credentials/c-passkey");
        Assert.DoesNotContain(keycloak.Requests, r => r.Method == "DELETE" && r.Url == $"{Realm}/users/old-id/credentials/c-password");
        keycloak.Single(HttpMethod.Delete, $"{Realm}/users/old-id/federated-identity/google");
        AssertJson("""{ "type": "password", "value": "from-the-apphost", "temporary": false }""",
            keycloak.Single(HttpMethod.Put, $"{Realm}/users/old-id/reset-password").Body);
        // The ways in go first and the sessions last: signed out any sooner, the old password would sign in again.
        Assert.Equal(new[]
        {
            $"PUT {Realm}/users/old-id/reset-password",
            $"DELETE {Realm}/users/old-id/credentials/c-otp",
            $"DELETE {Realm}/users/old-id/credentials/c-passkey",
            $"DELETE {Realm}/users/old-id/federated-identity/google",
            $"PUT {Realm}/users/old-id",
            $"POST {Realm}/users/old-id/logout",
            $"PUT {Realm}"
        }, Changes(keycloak));
        // Recorded from here on; registration, which this realm wasn't holding, isn't touched.
        AssertJson("""{ "attributes": { "tvtracker.mailAccount": "true", "tvtracker.adminAccount": "old-id" } }""",
            keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task An_account_taken_over_while_another_holds_the_admins_address_still_loses_every_way_in()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":true,"attributes":{} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"old-id","username":"site-admin","email":"mallory@example.net","enabled":true}]""")
            .On(HttpMethod.Get, $"{Realm}/users/old-id/credentials", """[{"id":"c-password","type":"password"},{"id":"c-otp","type":"otp"}]""")
            .On(HttpMethod.Get, $"{Realm}/users/old-id/federated-identity", """[{"identityProvider":"google","userId":"1"}]""")
            // Mallory's second account has site-admin@example.com: the first save of the user is refused.
            .On(HttpMethod.Put, $"{Realm}/users/old-id", status: System.Net.HttpStatusCode.Conflict)
            .On(HttpMethod.Put, $"{Realm}/users/old-id", status: System.Net.HttpStatusCode.NoContent);

        await RunAsync(keycloak, Deployed);

        Assert.Equal(new[]
        {
            $"PUT {Realm}/users/old-id/reset-password",
            $"DELETE {Realm}/users/old-id/credentials/c-otp",
            $"DELETE {Realm}/users/old-id/federated-identity/google",
            $"PUT {Realm}/users/old-id",
            $"PUT {Realm}/users/old-id",
            $"POST {Realm}/users/old-id/logout",
            $"PUT {Realm}"
        }, Changes(keycloak));
        // Not Mallory's address, and not the one that is taken: one nobody holds.
        var saved = System.Text.Json.Nodes.JsonNode.Parse(keycloak.Requests.Last(r => r.Method == "PUT" && r.Url == $"{Realm}/users/old-id").Body)!;
        Assert.Matches("^reclaimed-[0-9a-f]{32}@example\\.com$", saved["email"]!.GetValue<string>());
        Assert.True(saved["emailVerified"]!.GetValue<bool>());
        Assert.Empty(saved["requiredActions"]!.AsArray());
    }

    [Fact]
    public async Task An_account_whose_address_couldnt_be_put_back_is_signed_out_all_the_same_and_not_recorded()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":true,"attributes":{} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"old-id","username":"site-admin","email":"mallory@example.net","enabled":true}]""")
            .On(HttpMethod.Get, $"{Realm}/users/old-id/credentials", "[]")
            .On(HttpMethod.Get, $"{Realm}/users/old-id/federated-identity", "[]")
            .On(HttpMethod.Put, $"{Realm}/users/old-id", status: System.Net.HttpStatusCode.InternalServerError);

        // The client, not the seeder, which would wait and try again.
        await Assert.ThrowsAsync<HttpRequestException>(() => keycloak.Client(Deployed)
            .EnsureAdminAccountAsync("site-admin", "from-the-apphost", "site-admin@example.com", "App", "Admin", Ct));

        Assert.Equal(new[] { $"PUT {Realm}/users/old-id/reset-password", $"PUT {Realm}/users/old-id", $"POST {Realm}/users/old-id/logout" },
            Changes(keycloak));
    }

    [Fact]
    public async Task An_account_Keycloak_wont_create_because_the_name_or_address_is_taken_is_not_called_the_admin()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.registrationHeld":"true"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.Conflict);

        // The client, not the seeder, which would wait and try again.
        await Assert.ThrowsAsync<InvalidOperationException>(() => keycloak.Client(Deployed)
            .EnsureAdminAccountAsync("site-admin", "from-the-apphost", "site-admin@example.com", "App", "Admin", Ct));

        Assert.DoesNotContain(keycloak.Requests, r => r.Method == "PUT");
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
