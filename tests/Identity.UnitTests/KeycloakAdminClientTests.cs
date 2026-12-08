using System.Net;
using Identity.API.Services;
using static Identity.UnitTests.FakeKeycloak;

namespace Identity.UnitTests;

/// <summary>
/// The Keycloak admin client against canned answers (<see cref="FakeKeycloak"/>): how it gets its token, what it sends
/// for each thing it's asked to do to users, clients and the realm, and what it makes of Keycloak's refusals.
/// </summary>
public class KeycloakAdminClientTests
{
    private const string Users = $"{Realm}/users";
    private const string Clients = $"{Realm}/clients";
    private const string Google = $"{Realm}/identity-provider/instances/google";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The token ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_users_call_signs_in_as_the_service_account_and_carries_its_token()
    {
        var keycloak = new FakeKeycloak();

        await keycloak.Client().DeleteUserAsync("user-1", Ct);

        var token = keycloak.Single(HttpMethod.Post, RealmTokens);
        Assert.Equal("grant_type=client_credentials&client_id=tvtracker-identity-admin&client_secret=service-secret", token.Body);
        Assert.Null(token.Authorization);
        Assert.Equal($"Bearer {RealmToken}", keycloak.Single(HttpMethod.Delete, $"{Users}/user-1").Authorization);
    }

    [Fact]
    public async Task The_service_account_is_the_one_configuration_names_and_its_secret_is_sent_escaped()
    {
        var keycloak = new FakeKeycloak();

        await keycloak.Client(("Identity:AdminClientId", "another-admin"), ("Identity:AdminClientSecret", "s&cret =1")).DeleteUserAsync("user-1", Ct);

        Assert.Equal("grant_type=client_credentials&client_id=another-admin&client_secret=s%26cret+%3D1", keycloak.Single(HttpMethod.Post, RealmTokens).Body);
    }

    [Fact]
    public async Task A_slash_ending_Keycloaks_address_isnt_doubled()
    {
        var keycloak = new FakeKeycloak();

        await keycloak.Client(("Identity:Url", Url + "/")).DeleteUserAsync("user-1", Ct);

        Assert.Equal(["POST " + RealmTokens, $"DELETE {Users}/user-1"], keycloak.Requests.Select(r => $"{r.Method} {r.Url}"));
    }

    [Theory]
    [InlineData("Identity:Url")]
    [InlineData("Identity:AdminClientSecret")]
    public async Task Without_its_address_or_its_secret_nothing_is_asked_of_Keycloak(string missing)
    {
        var keycloak = new FakeKeycloak();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => keycloak.Client((missing, null)).DeleteUserAsync("user-1", Ct));

        Assert.Equal($"Missing {missing}", failure.Message);
        Assert.Empty(keycloak.Requests);
    }

    [Fact]
    public async Task A_refused_sign_in_fails_the_call_before_anything_is_changed()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Post, RealmTokens, """{"error":"unauthorized_client"}""", HttpStatusCode.Unauthorized);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => keycloak.Client().DeleteUserAsync("user-1", Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
        Assert.Empty(keycloak.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"access_token":null}""")]
    [InlineData("null")]
    public async Task An_answer_without_a_token_fails_the_call(string answer)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Post, RealmTokens, answer);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => keycloak.Client().UserExistsAsync("user-1", Ct));

        Assert.Equal("Keycloak returned no access token.", failure.Message);
        Assert.Empty(keycloak.Calls);
    }

    [Fact]
    public async Task Each_call_signs_in_afresh()
    {
        var keycloak = new FakeKeycloak();
        var client = keycloak.Client();

        await client.DeleteUserAsync("user-1", Ct);
        await client.DeleteUserAsync("user-2", Ct);

        Assert.Equal(2, keycloak.Requests.Count(r => r.Url == RealmTokens));
    }

    [Fact]
    public async Task The_master_realms_admin_signs_in_with_a_password_through_admin_cli()
    {
        var keycloak = new FakeKeycloak();

        var token = await keycloak.Client().GetMasterAdminTokenAsync("kc admin", "p&ss/word", Ct);

        Assert.Equal(MasterToken, token);
        Assert.Equal("grant_type=password&client_id=admin-cli&username=kc+admin&password=p%26ss%2Fword", keycloak.Single(HttpMethod.Post, MasterTokens).Body);
    }

    [Theory]
    [InlineData(null, "secret")]
    [InlineData("admin", null)]
    [InlineData("", "secret")]
    [InlineData("admin", "")]
    public async Task Without_a_master_admin_in_configuration_there_is_no_master_token_and_nothing_is_asked(string? username, string? password)
    {
        var keycloak = new FakeKeycloak();

        var token = await keycloak.Client(("Keycloak:AdminUsername", username), ("Keycloak:AdminPassword", password)).GetMasterAdminTokenAsync(Ct);

        Assert.Null(token);
        Assert.Empty(keycloak.Requests);
    }

    [Fact]
    public async Task The_master_admin_in_configuration_is_the_one_signed_in()
    {
        var keycloak = new FakeKeycloak();

        var token = await keycloak.Client(("Keycloak:AdminUsername", "admin"), ("Keycloak:AdminPassword", "secret")).GetMasterAdminTokenAsync(Ct);

        Assert.Equal(MasterToken, token);
        Assert.Equal("grant_type=password&client_id=admin-cli&username=admin&password=secret", keycloak.Single(HttpMethod.Post, MasterTokens).Body);
    }

    // --- Users -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_users_id_is_escaped_into_the_address()
    {
        var keycloak = new FakeKeycloak();

        await keycloak.Client().DeleteUserAsync("../clients/a b?x", Ct);

        Assert.Equal([$"DELETE {Users}/..%2Fclients%2Fa%20b%3Fx"], keycloak.Calls);
    }

    [Fact]
    public async Task Deleting_a_user_Keycloak_no_longer_has_is_not_a_failure()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Delete, $"{Users}/gone", status: HttpStatusCode.NotFound);

        await keycloak.Client().DeleteUserAsync("gone", Ct);

        Assert.Equal([$"DELETE {Users}/gone"], keycloak.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task A_delete_Keycloak_refuses_fails_and_says_how(HttpStatusCode status)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Delete, $"{Users}/user-1", status: status);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => keycloak.Client().DeleteUserAsync("user-1", Ct));

        Assert.Equal(status, failure.StatusCode);
    }

    [Fact]
    public async Task A_user_exists_when_Keycloak_has_them_and_not_when_it_answers_not_found()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Users}/here", """{"id":"here","username":"demo"}""");
        var client = keycloak.Client();

        Assert.True(await client.UserExistsAsync("here", Ct));
        Assert.False(await client.UserExistsAsync("not-here", Ct));
        Assert.All(keycloak.Requests.Where(r => r.Method == "GET"), r => Assert.Equal($"Bearer {RealmToken}", r.Authorization));
    }

    [Fact]
    public async Task Whether_a_user_exists_is_not_guessed_when_Keycloak_fails()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Users}/user-1", status: HttpStatusCode.ServiceUnavailable);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => keycloak.Client().UserExistsAsync("user-1", Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
    }

    [Fact]
    public async Task A_user_who_isnt_there_is_created_enabled_with_a_confirmed_address_and_a_lasting_password()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Users}?username=site-admin&exact=true", "[]");

        var created = await keycloak.Client().EnsureUserAsync("site-admin", "pa55 word", "site-admin@example.com", "App", "Admin", Ct);

        Assert.True(created);
        Assert.Equal([$"GET {Users}?username=site-admin&exact=true", $"POST {Users}"], keycloak.Calls);
        var sent = keycloak.Single(HttpMethod.Post, Users);
        Assert.Equal($"Bearer {RealmToken}", sent.Authorization);
        AssertJson("""
            {
              "username": "site-admin", "email": "site-admin@example.com", "firstName": "App", "lastName": "Admin",
              "enabled": true, "emailVerified": true,
              "credentials": [{ "type": "password", "value": "pa55 word", "temporary": false }]
            }
            """, sent.Body);
    }

    [Fact]
    public async Task A_user_who_is_there_gets_the_password_and_nothing_else()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Users}?username=site-admin&exact=true", """[{"id":"id-7","username":"site-admin"}]""");

        var created = await keycloak.Client().EnsureUserAsync("site-admin", "new-password", "site-admin@example.com", "App", "Admin", Ct);

        Assert.False(created);
        Assert.Equal([$"GET {Users}?username=site-admin&exact=true", $"PUT {Users}/id-7/reset-password"], keycloak.Calls);
        AssertJson("""{ "type": "password", "value": "new-password", "temporary": false }""", keycloak.Single(HttpMethod.Put, $"{Users}/id-7/reset-password").Body);
    }

    [Fact]
    public async Task A_username_is_looked_up_exactly_and_escaped()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Users}?username=a%26b%20c&exact=true", """[{"id":"id-1"}]""");

        Assert.False(await keycloak.Client().EnsureUserAsync("a&b c", "password", "a@example.com", "A", "B", Ct));
    }

    [Fact]
    public async Task A_user_made_by_someone_else_in_the_meantime_still_gets_the_password()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, $"{Users}?username=site-admin&exact=true", "[]")
            .On(HttpMethod.Get, $"{Users}?username=site-admin&exact=true", """[{"id":"id-9"}]""")
            .On(HttpMethod.Post, Users, status: HttpStatusCode.Conflict);

        var created = await keycloak.Client().EnsureUserAsync("site-admin", "the-password", "site-admin@example.com", "App", "Admin", Ct);

        Assert.False(created);
        Assert.Equal($"PUT {Users}/id-9/reset-password", keycloak.Calls[^1]);
    }

    [Fact]
    public async Task A_password_Keycloak_wont_take_fails_the_call()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, $"{Users}?username=site-admin&exact=true", """[{"id":"id-7"}]""")
            .On(HttpMethod.Put, $"{Users}/id-7/reset-password", """{"error":"invalidPasswordMinLengthMessage"}""", HttpStatusCode.BadRequest);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() =>
            keycloak.Client().EnsureUserAsync("site-admin", "short", "site-admin@example.com", "App", "Admin", Ct));

        Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
    }

    // --- Clients -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_clients_secret_is_set_by_sending_the_client_back_with_it()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """[{"id":"c-1","clientId":"tvtracker-web","redirectUris":["http://localhost/*"]}]""")
            .On(HttpMethod.Get, $"{Clients}/c-1/client-secret", """{"type":"secret","value":"the-old-one"}""");

        var changed = await keycloak.Client().SetClientSecretAsync("given-token", "tvtracker-web", "the-new-one", Ct);

        Assert.True(changed);
        var sent = keycloak.Single(HttpMethod.Put, $"{Clients}/c-1");
        AssertJson("""{"id":"c-1","clientId":"tvtracker-web","redirectUris":["http://localhost/*"],"secret":"the-new-one"}""", sent.Body);
        // The token given, not one of the client's own: only the master realm's admin may change clients.
        Assert.All(keycloak.Requests, r => Assert.Equal("Bearer given-token", r.Authorization));
    }

    [Fact]
    public async Task A_secret_that_is_already_the_clients_is_left_alone()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """[{"id":"c-1","clientId":"tvtracker-web"}]""")
            .On(HttpMethod.Get, $"{Clients}/c-1/client-secret", """{"type":"secret","value":"the-same"}""");

        Assert.False(await keycloak.Client().SetClientSecretAsync("given-token", "tvtracker-web", "the-same", Ct));
        Assert.DoesNotContain(keycloak.Requests, r => r.Method != "GET");
    }

    [Fact]
    public async Task A_client_with_no_secret_yet_is_given_one()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """[{"id":"c-1","clientId":"tvtracker-web"}]""")
            .On(HttpMethod.Get, $"{Clients}/c-1/client-secret", """{"type":"secret"}""");

        Assert.True(await keycloak.Client().SetClientSecretAsync("given-token", "tvtracker-web", "the-first", Ct));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"clientId":"tvtracker-web"}]""")]
    public async Task A_client_the_realm_doesnt_have_cant_be_given_a_secret_or_a_redirect(string found)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", found);
        var client = keycloak.Client();

        Assert.Null(await client.SetClientSecretAsync("given-token", "tvtracker-web", "secret", Ct));
        Assert.Null(await client.AllowRedirectAsync("given-token", "tvtracker-web", "https://app.example/*", Ct));
        Assert.DoesNotContain(keycloak.Requests, r => r.Method != "GET");
    }

    [Fact]
    public async Task A_service_client_the_realm_lacks_is_created_confidential_with_its_secret_and_the_apis_audience()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-internal", "[]");

        var created = await keycloak.Client().EnsureServiceClientAsync("given-token", "tvtracker-internal", "Internal calls", "internal-secret", Ct);

        Assert.True(created);
        AssertJson("""
            {
              "clientId": "tvtracker-internal", "name": "Internal calls", "enabled": true, "protocol": "openid-connect", "publicClient": false,
              "secret": "internal-secret", "standardFlowEnabled": false, "directAccessGrantsEnabled": false, "serviceAccountsEnabled": true,
              "protocolMappers": [{
                "name": "tvtracker-api-audience", "protocol": "openid-connect", "protocolMapper": "oidc-audience-mapper",
                "config": { "included.custom.audience": "tvtracker-api", "id.token.claim": "false", "access.token.claim": "true" }
              }]
            }
            """, keycloak.Single(HttpMethod.Post, Clients).Body);
    }

    [Fact]
    public async Task A_service_client_the_realm_has_is_not_made_again()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-internal", """[{"id":"c-2","clientId":"tvtracker-internal"}]""");

        Assert.False(await keycloak.Client().EnsureServiceClientAsync("given-token", "tvtracker-internal", "Internal calls", "internal-secret", Ct));
        Assert.Equal([$"GET {Clients}?clientId=tvtracker-internal"], keycloak.Calls);
    }

    [Fact]
    public async Task A_service_client_made_by_someone_else_in_the_meantime_doesnt_count_as_created()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-internal", "[]")
            .On(HttpMethod.Post, Clients, status: HttpStatusCode.Conflict);

        Assert.False(await keycloak.Client().EnsureServiceClientAsync("given-token", "tvtracker-internal", "Internal calls", "internal-secret", Ct));
    }

    [Fact]
    public async Task A_redirect_is_added_to_the_sign_in_and_sign_out_addresses_beside_the_ones_there()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """
            [{
              "id": "c-1", "clientId": "tvtracker-web", "redirectUris": ["http://localhost:5000/*"],
              "attributes": { "post.logout.redirect.uris": "http://localhost:5000/*##http://localhost:5001/*", "pkce.code.challenge.method": "S256" }
            }]
            """);

        var changed = await keycloak.Client().AllowRedirectAsync("given-token", "tvtracker-web", "https://app.example/*", Ct);

        Assert.True(changed);
        AssertJson("""
            {
              "id": "c-1", "clientId": "tvtracker-web", "redirectUris": ["http://localhost:5000/*", "https://app.example/*"],
              "attributes": {
                "post.logout.redirect.uris": "http://localhost:5000/*##http://localhost:5001/*##https://app.example/*",
                "pkce.code.challenge.method": "S256"
              }
            }
            """, keycloak.Single(HttpMethod.Put, $"{Clients}/c-1").Body);
    }

    [Fact]
    public async Task A_redirect_already_allowed_both_ways_changes_nothing()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """
            [{ "id": "c-1", "redirectUris": ["https://app.example/*"], "attributes": { "post.logout.redirect.uris": "https://app.example/*" } }]
            """);

        Assert.False(await keycloak.Client().AllowRedirectAsync("given-token", "tvtracker-web", "https://app.example/*", Ct));
        Assert.DoesNotContain(keycloak.Requests, r => r.Method != "GET");
    }

    [Fact]
    public async Task A_redirect_allowed_for_sign_in_only_is_added_for_sign_out_without_being_listed_twice()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """[{ "id": "c-1", "redirectUris": ["https://app.example/*"] }]""");

        Assert.True(await keycloak.Client().AllowRedirectAsync("given-token", "tvtracker-web", "https://app.example/*", Ct));
        AssertJson("""{ "id": "c-1", "redirectUris": ["https://app.example/*"], "attributes": { "post.logout.redirect.uris": "https://app.example/*" } }""",
            keycloak.Single(HttpMethod.Put, $"{Clients}/c-1").Body);
    }

    [Fact]
    public async Task A_client_with_no_addresses_at_all_gets_its_first()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, $"{Clients}?clientId=tvtracker-web", """[{ "id": "c-1" }]""");

        Assert.True(await keycloak.Client().AllowRedirectAsync("given-token", "tvtracker-web", "https://app.example/*", Ct));
        AssertJson("""{ "id": "c-1", "redirectUris": ["https://app.example/*"], "attributes": { "post.logout.redirect.uris": "https://app.example/*" } }""",
            keycloak.Single(HttpMethod.Put, $"{Clients}/c-1").Body);
    }

    // --- The realm ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"sslRequired":"none","bruteForceProtected":true}""")]
    [InlineData("""{"sslRequired":"external","bruteForceProtected":false}""")]
    [InlineData("{}")]
    public async Task A_realm_that_lacks_either_protection_is_given_both(string realm)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, realm);

        Assert.True(await keycloak.Client().HardenRealmAsync("given-token", Ct));
        var sent = keycloak.Single(HttpMethod.Put, Realm);
        AssertJson("""{"sslRequired":"external","bruteForceProtected":true}""", sent.Body);
        Assert.Equal("Bearer given-token", sent.Authorization);
    }

    [Fact]
    public async Task A_realm_that_has_both_protections_is_left_alone()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"sslRequired":"external","bruteForceProtected":true}""");

        Assert.False(await keycloak.Client().HardenRealmAsync("given-token", Ct));
        Assert.Equal(["GET " + Realm], keycloak.Calls);
    }

    [Fact]
    public async Task A_realm_that_cant_be_read_isnt_changed_and_the_failure_is_passed_on()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, status: HttpStatusCode.Forbidden);
        var client = keycloak.Client();

        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() => client.HardenRealmAsync("given-token", Ct))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() => client.SetLoginThemeAsync("given-token", "tvtracker", Ct))).StatusCode);
        Assert.DoesNotContain(keycloak.Requests, r => r.Method != "GET");
    }

    [Fact]
    public async Task The_sign_in_theme_is_set_on_a_realm_with_another_and_only_the_theme_is_sent()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"loginTheme":"keycloak","sslRequired":"external"}""");

        Assert.True(await keycloak.Client().SetLoginThemeAsync("given-token", "tvtracker", Ct));
        AssertJson("""{"loginTheme":"tvtracker"}""", keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task A_realm_with_no_theme_named_gets_the_apps_and_one_that_has_it_is_left_alone()
    {
        var none = new FakeKeycloak().On(HttpMethod.Get, Realm, "{}");
        var has = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"loginTheme":"tvtracker"}""");

        Assert.True(await none.Client().SetLoginThemeAsync("given-token", "tvtracker", Ct));
        Assert.False(await has.Client().SetLoginThemeAsync("given-token", "tvtracker", Ct));
        Assert.Equal(["GET " + Realm], has.Calls);
    }

    // --- Sign in with Google -----------------------------------------------------------------------------------------

    private const string GoogleProvider = """
        {
          "alias": "google", "providerId": "google", "enabled": true, "trustEmail": true,
          "config": { "clientId": "google-id", "clientSecret": "google-secret", "defaultScope": "openid profile email", "syncMode": "IMPORT" }
        }
        """;

    [Fact]
    public async Task A_realm_without_the_identity_provider_gets_it_trusting_the_address_it_confirms()
    {
        var keycloak = new FakeKeycloak();

        var outcome = await keycloak.Client().EnsureIdentityProviderAsync("given-token", "google", "google-id", "google-secret", Ct);

        Assert.Equal("added", outcome);
        Assert.Equal(["GET " + Google, $"POST {Realm}/identity-provider/instances"], keycloak.Calls);
        AssertJson(GoogleProvider, keycloak.Single(HttpMethod.Post, $"{Realm}/identity-provider/instances").Body);
    }

    [Fact]
    public async Task An_identity_provider_that_is_there_is_written_again_under_its_own_id_since_its_secret_cant_be_compared()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Google,
            """{"alias":"google","internalId":"idp-1","enabled":true,"config":{"clientId":"google-id","clientSecret":"**********"}}""");

        var outcome = await keycloak.Client().EnsureIdentityProviderAsync("given-token", "google", "google-id", "google-secret", Ct);

        Assert.Equal("kept", outcome);
        var expected = System.Text.Json.Nodes.JsonNode.Parse(GoogleProvider)!;
        expected["internalId"] = "idp-1";
        AssertJson(expected.ToJsonString(), keycloak.Single(HttpMethod.Put, Google).Body);
    }

    [Theory]
    [InlineData("""{"alias":"google","enabled":true,"config":{"clientId":"another-id"}}""")]
    [InlineData("""{"alias":"google","enabled":false,"config":{"clientId":"google-id"}}""")]
    [InlineData("""{"alias":"google"}""")]
    public async Task An_identity_provider_with_another_client_or_switched_off_is_brought_up_to_date(string existing)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Google, existing);

        var outcome = await keycloak.Client().EnsureIdentityProviderAsync("given-token", "google", "google-id", "google-secret", Ct);

        Assert.Equal("updated", outcome);
        AssertJson(GoogleProvider, keycloak.Single(HttpMethod.Put, Google).Body);
    }

    [Fact]
    public async Task An_identity_provider_Keycloak_refuses_fails_the_call()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Post, $"{Realm}/identity-provider/instances", """{"errorMessage":"Invalid client"}""", HttpStatusCode.BadRequest);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() =>
            keycloak.Client().EnsureIdentityProviderAsync("given-token", "google", "google-id", "google-secret", Ct));

        Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
    }
}
