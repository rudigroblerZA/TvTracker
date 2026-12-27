using System.Security.Claims;
using TvTracker;

namespace Catalog.UnitTests;

/// <summary>
/// Who is an admin or a moderator: whoever's token has the realm role, and nobody by name.
/// </summary>
public class AppAdminsTests
{
    private static ClaimsPrincipal Token(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Theory]
    [InlineData("""{"roles":["offline_access","tvtracker-admin"]}""", true, true)]
    [InlineData("""{"roles":["tvtracker-moderator"]}""", false, true)]
    [InlineData("""{"roles":["offline_access","tvtracker-admin-2","TVTRACKER-ADMIN"]}""", false, false)]
    [InlineData("""{"roles":[]}""", false, false)]
    [InlineData("""{"roles":"tvtracker-admin"}""", false, false)]
    [InlineData("""{"roles":[1,null]}""", false, false)]
    [InlineData("""["tvtracker-admin"]""", false, false)]
    [InlineData("tvtracker-admin", false, false)]
    [InlineData("", false, false)]
    public void The_realm_role_is_what_counts(string access, bool admin, bool moderator)
    {
        var user = Token(("sub", "1"), ("realm_access", access));

        Assert.Equal((admin, moderator), (AppAdmins.Is(user), AppAdmins.IsModerator(user)));
    }

    [Fact]
    public void A_username_or_a_clients_role_makes_nobody_one()
    {
        var user = Token(("sub", "1"), ("preferred_username", "admin"), ("name", "tvtracker-admin"), ("roles", "tvtracker-admin"),
            ("resource_access", """{"account":{"roles":["tvtracker-admin"]}}"""));

        Assert.False(AppAdmins.Is(user) || AppAdmins.IsModerator(user) || AppAdmins.IsModerator(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    [Fact]
    public void A_token_as_the_services_read_it_gives_the_role()
    {
        // Through the handler that validates tokens, which is what decides how a JSON claim comes out.
        var header = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode("""{"alg":"none"}""");
        var body = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode("""{"sub":"1","realm_access":{"roles":["offline_access","tvtracker-admin"]}}""");
        var token = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken($"{header}.{body}.");

        Assert.True(AppAdmins.Is(new ClaimsPrincipal(new ClaimsIdentity(token.Claims, "test"))));
    }
}
