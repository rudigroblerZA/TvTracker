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

    private const string AdminRole = "/admin/realms/tvtracker/roles/tvtracker-admin";
    private const string ModeratorRole = "/admin/realms/tvtracker/roles/tvtracker-moderator";

    /// <summary>
    /// A realm that has the app's roles already.
    /// </summary>
    private static FakeKeycloak WithRoles() => new FakeKeycloak()
        .On(HttpMethod.Get, AdminRole, """{"id":"r-admin","name":"tvtracker-admin"}""")
        .On(HttpMethod.Get, ModeratorRole, """{"id":"r-moderator","name":"tvtracker-moderator"}""");

    private static string Mapping(string userId) => $"{Realm}/users/{userId}/role-mappings/realm";

    private static int IndexOf(FakeKeycloak keycloak, string call) => keycloak.Calls.ToList().IndexOf(call);

    /// <summary>
    /// The calls that changed something, in the order they were made.
    /// </summary>
    private static string[] Changes(FakeKeycloak keycloak) => [.. keycloak.Calls.Where(c => !c.StartsWith("GET ", StringComparison.Ordinal))];

    [Fact]
    public async Task On_a_realm_holding_registration_the_admin_is_created_and_recorded_before_anyone_can_register()
    {
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.registrationHeld":"true","frontendUrl":"https://id.example"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, """[{"id":"new-id","username":"site-admin"}]""");

        await RunAsync(keycloak, Deployed);

        var opened = keycloak.Single(HttpMethod.Put, Realm);
        Assert.Equal($"Bearer {MasterToken}", opened.Authorization);
        AssertJson("""
            { "registrationAllowed": true, "attributes": { "frontendUrl": "https://id.example", "tvtracker.adminAccount": "new-id", "tvtracker.rolesGiven": "true" } }
            """, opened.Body);
        var created = IndexOf(keycloak, $"POST {Realm}/users");
        Assert.True(created >= 0 && created < IndexOf(keycloak, $"PUT {Realm}"), "Registration was opened before the admin account was created.");
        Assert.True(IndexOf(keycloak, $"POST {Mapping("new-id")}") is var given && given > created && given < IndexOf(keycloak, $"PUT {Realm}"),
            "Registration was opened before the admin account had its role.");
    }

    [Fact]
    public async Task The_account_on_record_gets_the_configured_password_and_the_realm_is_left_as_it_is()
    {
        // Registration closed by hand, on a realm that isn't waiting for the admin: it stays closed.
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.adminAccount":"admin-id","tvtracker.rolesGiven":"true"} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"admin-id","username":"site-admin","email":"me@example.org"}]""");

        await RunAsync(keycloak, Deployed);

        AssertJson("""{ "type": "password", "value": "from-the-apphost", "temporary": false }""",
            keycloak.Single(HttpMethod.Put, $"{Realm}/users/admin-id/reset-password").Body);
        Assert.DoesNotContain(keycloak.Requests, r => r.Method != "GET" && r.Url is Realm or $"{Realm}/users" or $"{Realm}/users/admin-id");
    }

    private static readonly (string Key, string? Value)[] WithAddress = [.. Deployed, ("Admin:Account:Email", " Boss@example.org ")];

    private static FakeKeycloak WithRecordedAdmin(string email, string verified = "true") => WithRoles()
        .On(HttpMethod.Get, Realm, """{"attributes":{"tvtracker.adminAccount":"admin-id","tvtracker.rolesGiven":"true"} }""")
        .On(HttpMethod.Get, Lookup, $$"""[{"id":"admin-id","username":"site-admin","firstName":"App","email":"{{email}}","emailVerified":{{verified}}}]""");

    [Fact]
    public async Task An_address_set_later_reaches_the_account_on_record()
    {
        var keycloak = WithRecordedAdmin("site-admin@example.com");

        await RunAsync(keycloak, WithAddress);

        AssertJson("""{ "id": "admin-id", "username": "site-admin", "firstName": "App", "email": "Boss@example.org", "emailVerified": true }""",
            keycloak.Single(HttpMethod.Put, $"{Realm}/users/admin-id").Body);
    }

    [Fact]
    public async Task An_address_the_account_has_already_isnt_sent_again()
    {
        var keycloak = WithRecordedAdmin("boss@example.org");

        await RunAsync(keycloak, WithAddress);

        Assert.Equal([$"PUT {Realm}/users/admin-id/reset-password", $"POST {Mapping("admin-id")}"], Changes(keycloak));
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Conflict)]
    [InlineData(System.Net.HttpStatusCode.BadRequest)]
    public async Task An_address_Keycloak_refuses_leaves_the_admin_with_its_own_and_everything_else_done(System.Net.HttpStatusCode refusal)
    {
        var keycloak = WithRecordedAdmin("site-admin@example.com")
            .On(HttpMethod.Put, $"{Realm}/users/admin-id", status: refusal);

        await RunAsync(keycloak, WithAddress);

        keycloak.Single(HttpMethod.Put, $"{Realm}/users/admin-id");
        keycloak.Single(HttpMethod.Post, Mapping("admin-id"));
    }

    [Fact]
    public async Task What_isnt_an_address_is_left_out_rather_than_stopping_the_admin_account()
    {
        var keycloak = WithRecordedAdmin("site-admin@example.com");

        await RunAsync(keycloak, [.. Deployed, ("Admin:Account:Email", "not an address")]);

        Assert.Equal([$"PUT {Realm}/users/admin-id/reset-password", $"POST {Mapping("admin-id")}"], Changes(keycloak));
    }

    [Fact]
    public async Task A_new_admin_account_is_made_without_an_address_Keycloak_wont_take()
    {
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.registrationHeld":"true"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, """[{"id":"new-id","username":"site-admin"}]""")
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.BadRequest)
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.Created);

        await RunAsync(keycloak, WithAddress);

        Assert.Matches("@example\\.com\"", keycloak.Requests.Last(r => r.Method == "POST" && r.Url == $"{Realm}/users").Body);
        // Registration, which waits for the admin, is opened.
        Assert.Contains("\"registrationAllowed\":true", keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task A_new_admin_account_is_made_with_the_configured_address()
    {
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"attributes":{} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, """[{"id":"new-id","username":"site-admin"}]""");

        await RunAsync(keycloak, WithAddress);

        Assert.Equal("Boss@example.org", System.Text.Json.Nodes.JsonNode.Parse(keycloak.Single(HttpMethod.Post, $"{Realm}/users").Body)!["email"]!.GetValue<string>());
    }

    [Fact]
    public async Task Somebody_elses_account_under_the_admins_name_is_switched_off_and_never_given_the_password()
    {
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.adminAccount":"admin-id","tvtracker.registrationHeld":"true"} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"squatter-id","username":"site-admin","email":"site-admin@example.com","firstName":"App","lastName":"Admin","enabled":true,"emailVerified":true}]""");

        await RunAsync(keycloak, Deployed);

        Assert.DoesNotContain(keycloak.Requests, r => r.Url.EndsWith("/reset-password", StringComparison.Ordinal));
        AssertJson("""
            { "id": "squatter-id", "username": "site-admin", "email": "site-admin@example.com", "firstName": "App", "lastName": "Admin", "enabled": false, "emailVerified": true }
            """, keycloak.Single(HttpMethod.Put, $"{Realm}/users/squatter-id").Body);
        keycloak.Single(HttpMethod.Post, $"{Realm}/users/squatter-id/logout");
        Assert.DoesNotContain(keycloak.Requests, r => r.Url == Mapping("squatter-id"));
        // Neither recorded as the app's, nor registration opened on the strength of it.
        Assert.DoesNotContain(keycloak.Requests, r => r.Method == "PUT" && r.Url == Realm);
    }

    [Fact]
    public async Task An_account_from_before_there_was_a_record_is_taken_over_with_nothing_left_to_its_earlier_holder()
    {
        var keycloak = WithRoles()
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
            $"POST {Mapping("old-id")}",
            $"PUT {Realm}"
        }, Changes(keycloak));
        // Recorded from here on; registration, which this realm wasn't holding, isn't touched.
        AssertJson("""{ "attributes": { "tvtracker.mailAccount": "true", "tvtracker.adminAccount": "old-id", "tvtracker.rolesGiven": "true" } }""",
            keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task An_account_taken_over_while_another_holds_the_admins_address_still_loses_every_way_in()
    {
        var keycloak = WithRoles()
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
            $"POST {Mapping("old-id")}",
            $"PUT {Realm}"
        }, Changes(keycloak));
        // Not Mallory's address, and not the one that is taken: one nobody holds.
        var saved = System.Text.Json.Nodes.JsonNode.Parse(keycloak.Requests.Last(r => r.Method == "PUT" && r.Url == $"{Realm}/users/old-id").Body)!;
        Assert.Matches("^app-admin-[0-9a-f]{32}@example\\.com$", saved["email"]!.GetValue<string>());
        Assert.True(saved["emailVerified"]!.GetValue<bool>());
        Assert.Empty(saved["requiredActions"]!.AsArray());
    }

    [Fact]
    public async Task An_account_whose_address_couldnt_be_put_back_is_signed_out_all_the_same_and_not_recorded()
    {
        var keycloak = WithRoles()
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
    public async Task A_realm_without_the_roles_gets_them_and_the_admin_is_given_the_admins()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"attributes":{"tvtracker.adminAccount":"admin-id","tvtracker.rolesGiven":"true"} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"admin-id","username":"site-admin"}]""")
            .On(HttpMethod.Get, AdminRole, status: System.Net.HttpStatusCode.NotFound)
            .On(HttpMethod.Get, AdminRole, """{"id":"r-admin","name":"tvtracker-admin"}""")
            .On(HttpMethod.Get, ModeratorRole, status: System.Net.HttpStatusCode.NotFound)
            .On(HttpMethod.Get, ModeratorRole, """{"id":"r-moderator","name":"tvtracker-moderator"}""");

        await RunAsync(keycloak, Deployed);

        Assert.Equal(["tvtracker-admin", "tvtracker-moderator"], keycloak.Requests.Where(r => r.Method == "POST" && r.Url == $"{Realm}/roles")
            .Select(r => System.Text.Json.Nodes.JsonNode.Parse(r.Body)!["name"]!.GetValue<string>()));
        AssertJson("""[{ "id": "r-admin", "name": "tvtracker-admin" }]""", keycloak.Single(HttpMethod.Post, Mapping("admin-id")).Body);
    }

    [Fact]
    public async Task An_admin_made_in_place_of_the_one_on_record_is_not_switched_off_when_the_attempt_that_made_it_failed()
    {
        // As after an operator deleted the account that had taken the name: the record is of one that is gone.
        // Keycloak makes the account, but its answer is an error.
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"attributes":{"tvtracker.adminAccount":"old-id","tvtracker.registrationHeld":"true"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.InternalServerError);

        // The client, not the seeder, which would wait and try again.
        await Assert.ThrowsAsync<HttpRequestException>(() => EnsureAsync(keycloak));

        // The record of the old one went first; registration is still held, and the roles not called given.
        var forgotten = keycloak.Single(HttpMethod.Put, Realm).Body;
        AssertJson("""{ "attributes": { "tvtracker.registrationHeld": "true" } }""", forgotten);
        Assert.True(IndexOf(keycloak, $"PUT {Realm}") < IndexOf(keycloak, $"POST {Realm}/users"), "The account was made while another was on record.");

        // The next attempt finds the realm so, with the new account in it.
        var next = WithRoles()
            .On(HttpMethod.Get, Realm, forgotten)
            .On(HttpMethod.Get, Lookup, """[{"id":"new-id","username":"site-admin","enabled":true}]""")
            .On(HttpMethod.Get, $"{Realm}/users/new-id/credentials", """[{"id":"c-password","type":"password"}]""")
            .On(HttpMethod.Get, $"{Realm}/users/new-id/federated-identity", "[]");

        Assert.Equal(AdminAccountOutcome.Reclaimed, await EnsureAsync(next));

        Assert.True(System.Text.Json.Nodes.JsonNode.Parse(next.Single(HttpMethod.Put, $"{Realm}/users/new-id").Body)!["enabled"]!.GetValue<bool>());
        AssertJson("""{ "registrationAllowed": true, "attributes": { "tvtracker.adminAccount": "new-id", "tvtracker.rolesGiven": "true" } }""",
            next.Single(HttpMethod.Put, Realm).Body);
    }

    private static Task<AdminAccountOutcome> EnsureAsync(FakeKeycloak keycloak) => keycloak.Client(Deployed)
        .EnsureAdminAccountAsync("site-admin", "from-the-apphost", "site-admin@example.com", "App", "Admin", Ct);

    [Fact]
    public async Task An_admin_whose_address_another_account_holds_is_created_with_one_nobody_does()
    {
        var keycloak = WithRoles()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":true,"attributes":{} }""")
            // Free before the first try and after it.
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, """[{"id":"new-id","username":"site-admin"}]""")
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.Conflict)
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.Created);

        Assert.Equal(AdminAccountOutcome.Created, await EnsureAsync(keycloak));

        var tries = keycloak.Requests.Where(r => r.Method == "POST" && r.Url == $"{Realm}/users").Select(r => System.Text.Json.Nodes.JsonNode.Parse(r.Body)!).ToList();
        Assert.Equal(["site-admin", "site-admin"], tries.Select(t => t["username"]!.GetValue<string>()));
        Assert.Equal("site-admin@example.com", tries[0]["email"]!.GetValue<string>());
        Assert.Matches("^app-admin-[0-9a-f]{32}@example\\.com$", tries[1]["email"]!.GetValue<string>());
        AssertJson("""[{ "id": "r-admin", "name": "tvtracker-admin" }]""", keycloak.Single(HttpMethod.Post, Mapping("new-id")).Body);
        AssertJson("""{ "attributes": { "tvtracker.adminAccount": "new-id", "tvtracker.rolesGiven": "true" } }""", keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task A_name_taken_while_the_admin_is_made_again_leaves_the_record_that_tells_it_isnt_the_apps()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"attributes":{"tvtracker.adminAccount":"old-id","frontendUrl":"https://id.example"} }""")
            .On(HttpMethod.Get, Realm, """{"attributes":{"tvtracker.adminAccount":"old-id","frontendUrl":"https://id.example"} }""")
            .On(HttpMethod.Get, Realm, """{"attributes":{"frontendUrl":"https://id.example"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            .On(HttpMethod.Get, Lookup, """[{"id":"squatter-id","username":"site-admin"}]""")
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.Conflict);

        await Assert.ThrowsAsync<InvalidOperationException>(() => EnsureAsync(keycloak));

        // So the next attempt switches the squatter's off (the test of that is above).
        var saves = keycloak.Requests.Where(r => r.Method == "PUT" && r.Url == Realm).Select(r => r.Body).ToList();
        Assert.Equal(2, saves.Count);
        AssertJson("""{ "attributes": { "frontendUrl": "https://id.example" } }""", saves[0]);
        AssertJson("""{ "attributes": { "frontendUrl": "https://id.example", "tvtracker.adminAccount": "old-id" } }""", saves[1]);
    }

    [Fact]
    public async Task The_accounts_configuration_named_admins_and_moderators_are_given_the_roles_once()
    {
        (string, string?)[] settings = [.. Deployed, ("Admin:Users:0", "site-admin"), ("Admin:Users:1", "alice"), ("Moderation:Users:0", "mira"), ("Moderation:Users:1", "nobody")];
        FakeKeycloak Keycloak(string attributes) => WithRoles()
            .On(HttpMethod.Get, Realm, $$"""{"attributes":{{attributes}} }""")
            .On(HttpMethod.Get, Lookup, """[{"id":"admin-id","username":"site-admin"}]""")
            .On(HttpMethod.Get, $"{Realm}/users?username=alice&exact=true", """[{"id":"alice-id","username":"alice"}]""")
            .On(HttpMethod.Get, $"{Realm}/users?username=mira&exact=true", """[{"id":"mira-id","username":"mira"}]""")
            .On(HttpMethod.Get, $"{Realm}/users?username=nobody&exact=true", "[]");
        var first = Keycloak("""{"tvtracker.adminAccount":"admin-id"}""");
        var later = Keycloak("""{"tvtracker.adminAccount":"admin-id","tvtracker.rolesGiven":"true"}""");

        await RunAsync(first, settings);
        await RunAsync(later, settings);

        AssertJson("""[{ "id": "r-admin", "name": "tvtracker-admin" }]""", first.Single(HttpMethod.Post, Mapping("alice-id")).Body);
        AssertJson("""[{ "id": "r-moderator", "name": "tvtracker-moderator" }]""", first.Single(HttpMethod.Post, Mapping("mira-id")).Body);
        first.Single(HttpMethod.Post, Mapping("admin-id"));
        AssertJson("""{ "attributes": { "tvtracker.adminAccount": "admin-id", "tvtracker.rolesGiven": "true" } }""", first.Single(HttpMethod.Put, Realm).Body);
        // From then on whoever has registered one of those names since is nobody special.
        Assert.Equal([$"PUT {Realm}/users/admin-id/reset-password", $"POST {Mapping("admin-id")}"], Changes(later));
    }

    [Fact]
    public async Task An_account_Keycloak_wont_create_because_the_name_is_taken_is_not_called_the_admin()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"registrationAllowed":false,"attributes":{"tvtracker.registrationHeld":"true"} }""")
            .On(HttpMethod.Get, Lookup, "[]")
            // Registered between the lookup and the create.
            .On(HttpMethod.Get, Lookup, """[{"id":"squatter-id","username":"site-admin"}]""")
            .On(HttpMethod.Post, $"{Realm}/users", status: System.Net.HttpStatusCode.Conflict);

        // The client, not the seeder, which would wait and try again.
        await Assert.ThrowsAsync<InvalidOperationException>(() => EnsureAsync(keycloak));

        keycloak.Single(HttpMethod.Post, $"{Realm}/users");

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
