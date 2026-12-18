using System.Net;
using System.Text.Json.Nodes;
using Identity.API.Services;
using static Identity.UnitTests.FakeKeycloak;

namespace Identity.UnitTests;

/// <summary>
/// The realm's mail account as the admin client keeps it (<see cref="FakeKeycloak"/>): set from configuration and
/// marked as the app's, taken away when the app no longer has one, renamed with the app, and never touched when
/// somebody set it by hand in Keycloak's console.
/// </summary>
public class KeycloakMailAccountTests
{
    private const string Users = $"{Realm}/users";
    private const string Unconfirmed = $"{Users}?emailVerified=false&briefRepresentation=true&first=0&max=200";

    /// <summary>
    /// The account in <see cref="WithMail"/>, as the realm holds it once set.
    /// </summary>
    private const string Smtp = """
        "host": "smtp.example.org", "port": "587", "from": "hello@example.org", "fromDisplayName": "Couch Club",
        "auth": "true", "user": "apikey", "starttls": "true", "ssl": "false"
        """;

    private static readonly (string Key, string? Value)[] MasterAdmin = [("Keycloak:AdminUsername", "admin"), ("Keycloak:AdminPassword", "secret")];

    private static readonly (string Key, string? Value)[] WithMail =
    [
        .. MasterAdmin,
        ("Keycloak:Smtp:Host", "smtp.example.org"), ("Keycloak:Smtp:From", "hello@example.org"), ("Keycloak:Smtp:User", "apikey"),
        ("Keycloak:Smtp:Password", "mail-password"), ("Branding:AppName", "Couch Club")
    ];

    private static KeycloakAdminClient Client(FakeKeycloak keycloak, (string Key, string? Value)[] settings, params (string Key, string? Value)[] more) =>
        keycloak.Client([.. settings, .. more]);

    [Fact]
    public async Task Without_a_master_admin_the_mail_account_is_left_as_it_is()
    {
        var keycloak = new FakeKeycloak();
        var client = Client(keycloak, WithMail, ("Keycloak:AdminPassword", null));

        await client.ApplyMailAccountAsync(null, Ct);
        await client.RenameMailAsync("Sofa Society", Ct);

        Assert.Empty(keycloak.Requests);
    }

    [Fact]
    public async Task The_mail_account_goes_on_the_realm_with_its_password_marked_as_the_apps_and_the_realms_other_attributes_kept()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"verifyEmail":true,"attributes":{"frontendUrl":"https://id.example"} }""");

        await Client(keycloak, WithMail).ApplyMailAccountAsync(null, Ct);

        Assert.Equal(["GET " + Realm, "PUT " + Realm], keycloak.Calls);
        var sent = keycloak.Single(HttpMethod.Put, Realm);
        Assert.Equal($"Bearer {MasterToken}", sent.Authorization);
        AssertJson($$"""
            {
              "smtpServer": { {{Smtp}}, "password": "mail-password" },
              "verifyEmail": true, "resetPasswordAllowed": true,
              "attributes": { "frontendUrl": "https://id.example", "tvtracker.mailAccount": "true" }
            }
            """, sent.Body);
    }

    [Fact]
    public async Task Mail_comes_from_the_name_an_admin_set_in_settings()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"verifyEmail":true}""");

        await Client(keycloak, WithMail).ApplyMailAccountAsync(" Sofa Society ", Ct);

        Assert.Equal("Sofa Society", JsonNode.Parse(keycloak.Single(HttpMethod.Put, Realm).Body)!["smtpServer"]!["fromDisplayName"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_server_that_asks_for_no_sign_in_is_sent_no_user_and_no_password()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"verifyEmail":true}""");
        var client = Client(keycloak, MasterAdmin, ("Keycloak:Smtp:Host", "localhost"), ("Keycloak:Smtp:From", "hello@example.org"), ("Keycloak:Smtp:Port", "1025"));

        await client.ApplyMailAccountAsync(null, Ct);

        AssertJson("""
            { "host": "localhost", "port": "1025", "from": "hello@example.org", "fromDisplayName": "TV Tracker", "auth": "false", "user": "", "starttls": "false", "ssl": "false" }
            """, JsonNode.Parse(keycloak.Single(HttpMethod.Put, Realm).Body)!["smtpServer"]!.ToJsonString());
    }

    [Fact]
    public async Task Switching_confirming_on_first_counts_every_account_with_an_address_as_confirmed()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"verifyEmail":false}""")
            .On(HttpMethod.Get, Unconfirmed, """[{"id":"u-1","email":"a@example.org"},{"id":"u-2"},{"id":"u-3","email":""},{"id":"u-4","email":"d@example.org"}]""");

        await Client(keycloak, WithMail).ApplyMailAccountAsync(null, Ct);

        // The accounts first, the switch last: a failure part-way leaves nobody held at the door.
        Assert.Equal(["GET " + Realm, "GET " + Unconfirmed, $"PUT {Users}/u-1", $"PUT {Users}/u-4", "PUT " + Realm], keycloak.Calls);
        AssertJson("""{"emailVerified":true}""", keycloak.Single(HttpMethod.Put, $"{Users}/u-1").Body);
        Assert.True(JsonNode.Parse(keycloak.Single(HttpMethod.Put, Realm).Body)!["verifyEmail"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Accounts_are_read_a_page_at_a_time_until_a_page_comes_back_short()
    {
        var full = "[" + string.Join(",", Enumerable.Range(0, 200).Select(i => $$"""{"id":"u-{{i}}","email":"u{{i}}@example.org"}""")) + "]";
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"verifyEmail":false}""")
            .On(HttpMethod.Get, Unconfirmed, full)
            .On(HttpMethod.Get, Unconfirmed.Replace("first=0", "first=200"), """[{"id":"u-200","email":"last@example.org"}]""");

        await Client(keycloak, WithMail).ApplyMailAccountAsync(null, Ct);

        Assert.Equal(201, keycloak.Calls.Count(c => c.StartsWith($"PUT {Users}/", StringComparison.Ordinal)));
        Assert.Contains($"PUT {Users}/u-200", keycloak.Calls);
        Assert.DoesNotContain(keycloak.Calls, c => c.Contains("first=400", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_account_that_cant_be_confirmed_stops_the_switch_being_made()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"verifyEmail":false}""")
            .On(HttpMethod.Get, Unconfirmed, """[{"id":"u-1","email":"a@example.org"}]""")
            .On(HttpMethod.Put, $"{Users}/u-1", status: HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<HttpRequestException>(() => Client(keycloak, WithMail).ApplyMailAccountAsync(null, Ct));

        Assert.DoesNotContain("PUT " + Realm, keycloak.Calls);
    }

    [Fact]
    public async Task Told_not_to_confirm_addresses_nobody_is_marked_and_confirming_is_switched_off()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"verifyEmail":true}""");

        await Client(keycloak, WithMail, ("Keycloak:Smtp:VerifyEmail", "false")).ApplyMailAccountAsync(null, Ct);

        Assert.Equal(["GET " + Realm, "PUT " + Realm], keycloak.Calls);
        Assert.False(JsonNode.Parse(keycloak.Single(HttpMethod.Put, Realm).Body)!["verifyEmail"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_mail_account_Keycloak_refuses_fails_the_call()
    {
        var keycloak = new FakeKeycloak()
            .On(HttpMethod.Get, Realm, """{"verifyEmail":true}""")
            .On(HttpMethod.Put, Realm, """{"errorMessage":"Invalid port"}""", HttpStatusCode.BadRequest);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Client(keycloak, WithMail).ApplyMailAccountAsync(null, Ct));

        Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
    }

    [Fact]
    public async Task With_no_mail_account_any_more_the_one_the_app_set_is_taken_away_and_confirming_and_resetting_stop()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm,
            $$"""{"verifyEmail":true,"smtpServer":{ {{Smtp}} },"attributes":{"tvtracker.mailAccount":"true","frontendUrl":"https://id.example"} }""");

        await Client(keycloak, MasterAdmin).ApplyMailAccountAsync(null, Ct);

        AssertJson("""
            { "smtpServer": {}, "verifyEmail": false, "resetPasswordAllowed": false, "attributes": { "tvtracker.mailAccount": "false", "frontendUrl": "https://id.example" } }
            """, keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Theory]
    [InlineData("""{"verifyEmail":true,"smtpServer":{"host":"smtp.by-hand.example","from":"me@by-hand.example"}}""")]
    [InlineData("""{"smtpServer":{"host":"smtp.by-hand.example"},"attributes":{"tvtracker.mailAccount":"false"}}""")]
    [InlineData("{}")]
    public async Task With_no_mail_account_one_set_by_hand_in_Keycloak_stays(string realm)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, realm);

        await Client(keycloak, MasterAdmin).ApplyMailAccountAsync(null, Ct);

        Assert.Equal(["GET " + Realm], keycloak.Calls);
    }

    [Fact]
    public async Task Renaming_changes_the_name_mail_comes_from_and_sends_the_rest_of_the_account_back_as_the_realm_has_it()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm,
            $$"""{"verifyEmail":false,"smtpServer":{ {{Smtp}}, "password": "**********", "replyTo": "help@example.org" },"attributes":{"tvtracker.mailAccount":"true"} }""");

        await Client(keycloak, WithMail).RenameMailAsync("Sofa Society", Ct);

        // The mask goes back as it came: Keycloak keeps the stored password when it gets it.
        AssertJson($$"""
            { "smtpServer": { {{Smtp.Replace("Couch Club", "Sofa Society")}}, "password": "**********", "replyTo": "help@example.org" } }
            """, keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Theory]
    // Already that name.
    [InlineData("Couch Club", """{"smtpServer":{"host":"smtp.example.org","fromDisplayName":"Couch Club"},"attributes":{"tvtracker.mailAccount":"true"}}""")]
    // Set by hand in Keycloak's console.
    [InlineData("Sofa Society", """{"smtpServer":{"host":"smtp.example.org","fromDisplayName":"Couch Club"}}""")]
    // Marked as the app's, but with no account on the realm.
    [InlineData("Sofa Society", """{"attributes":{"tvtracker.mailAccount":"true"}}""")]
    public async Task Renaming_leaves_alone_an_account_that_has_the_name_or_isnt_the_apps(string name, string realm)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, realm);

        await Client(keycloak, WithMail).RenameMailAsync(name, Ct);

        Assert.Equal(["GET " + Realm], keycloak.Calls);
    }

    [Fact]
    public async Task Renaming_does_nothing_for_an_app_with_no_mail_account()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm,
            """{"smtpServer":{"host":"smtp.example.org","fromDisplayName":"Old"},"attributes":{"tvtracker.mailAccount":"true"}}""");

        await Client(keycloak, MasterAdmin).RenameMailAsync("Sofa Society", Ct);

        Assert.DoesNotContain(keycloak.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task A_configured_from_name_wins_over_the_apps_when_renaming()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm,
            """{"smtpServer":{"host":"smtp.example.org","fromDisplayName":"Old"},"attributes":{"tvtracker.mailAccount":"true"}}""");

        await Client(keycloak, WithMail, ("Keycloak:Smtp:FromName", "Couch Club Mail")).RenameMailAsync("Sofa Society", Ct);

        Assert.Equal("Couch Club Mail", JsonNode.Parse(keycloak.Single(HttpMethod.Put, Realm).Body)!["smtpServer"]!["fromDisplayName"]!.GetValue<string>());
    }

    [Theory]
    // An admin's name in Settings.
    [InlineData("Sofa Society", "Sofa Society")]
    // None there: the name the app was started with.
    [InlineData(null, "Couch Club")]
    public async Task The_realm_takes_the_apps_name_for_the_sign_in_pages(string? inSettings, string expected)
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"displayName":"TV Tracker","loginTheme":"tvtracker"}""");

        Assert.True(await Client(keycloak, WithMail).RenameRealmAsync(inSettings, Ct));

        AssertJson($$"""{ "displayName": "{{expected}}" }""", keycloak.Single(HttpMethod.Put, Realm).Body);
    }

    [Fact]
    public async Task A_realm_that_has_the_apps_name_or_no_master_admin_is_left_as_it_is()
    {
        var keycloak = new FakeKeycloak().On(HttpMethod.Get, Realm, """{"displayName":"Couch Club"}""");

        Assert.False(await Client(keycloak, WithMail).RenameRealmAsync(null, Ct));
        Assert.False(await Client(keycloak, WithMail, ("Keycloak:AdminPassword", null)).RenameRealmAsync("Sofa Society", Ct));

        Assert.Equal(["GET " + Realm], keycloak.Calls);
    }
}
