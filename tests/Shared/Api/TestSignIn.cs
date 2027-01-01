using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenFeature.Providers.Memory;

namespace TvTracker.Tests;

/// <summary>
/// Sign-in for a service's endpoints on an in-memory server: a request is the member's whose id its
/// <see cref="UserHeader"/> header gives, and a visitor's without one. The other headers fill in the claims a token
/// from Keycloak carries: the name shown, the sign-in name, the email address and a realm role (what makes someone an app
/// admin or a moderator, <see cref="AppAdmins"/>).
/// </summary>
public sealed class TestSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Name = "test";
    public const string UserHeader = "X-Test-User";
    public const string NameHeader = "X-Test-Name";
    public const string UsernameHeader = "X-Test-Username";
    public const string EmailHeader = "X-Test-Email";
    public const string EmailVerifiedHeader = "X-Test-Email-Verified";
    public const string RoleHeader = "X-Test-Role";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers[UserHeader].FirstOrDefault() is not { Length: > 0 } userId)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
        List<Claim> claims = [new("sub", userId)];
        if (Request.Headers[NameHeader].FirstOrDefault() is { Length: > 0 } name)
        {
            claims.Add(new Claim("name", name));
        }
        if (Request.Headers[UsernameHeader].FirstOrDefault() is { Length: > 0 } username)
        {
            claims.Add(new Claim("preferred_username", username));
        }
        if (Request.Headers[EmailHeader].FirstOrDefault() is { Length: > 0 } email)
        {
            claims.Add(new Claim("email", email));
        }
        if (Request.Headers[EmailVerifiedHeader].FirstOrDefault() is { Length: > 0 } verified)
        {
            claims.Add(new Claim("email_verified", verified));
        }
        if (Request.Headers[RoleHeader].FirstOrDefault() is { Length: > 0 } role)
        {
            claims.Add(new Claim(AppAdmins.RolesClaim, $$"""{"roles":["offline_access","{{role}}"]}"""));
        }
        var identity = new ClaimsIdentity(claims, Name, "name", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
    }
}

public static class TestApi
{
    /// <summary>
    /// Makes <see cref="TestSignIn"/> the way requests are signed in, with the authorization the endpoints ask for.
    /// </summary>
    public static IServiceCollection AddTestSignIn(this IServiceCollection services)
    {
        services.AddAuthentication(TestSignIn.Name).AddScheme<AuthenticationSchemeOptions, TestSignIn>(TestSignIn.Name, null);
        services.AddAuthorization();
        return services;
    }

    /// <summary>
    /// Makes the client's requests a member's: their id, and whichever of the name, sign-in name, email, realm role and whether
    /// that email is confirmed are given.
    /// </summary>
    public static HttpClient SignedInAs(this HttpClient client, string userId, string? name = null, string? username = null, string? email = null,
        string? role = null, bool? emailVerified = null)
    {
        client.DefaultRequestHeaders.Add(TestSignIn.UserHeader, userId);
        foreach (var (header, value) in new[]
        {
            (TestSignIn.NameHeader, name), (TestSignIn.UsernameHeader, username), (TestSignIn.EmailHeader, email), (TestSignIn.RoleHeader, role),
            (TestSignIn.EmailVerifiedHeader, emailVerified?.ToString().ToLowerInvariant())
        })
        {
            if (value is not null)
            {
                client.DefaultRequestHeaders.Add(header, value);
            }
        }
        return client;
    }

    /// <summary>
    /// Every flag in <see cref="FeatureFlags"/>, on, for OpenFeature's in-memory provider; those in
    /// <paramref name="off"/> are off.
    /// </summary>
    public static Dictionary<string, Flag> AllFlagsOn(params string[] off) => FeatureFlags.All
        .ToDictionary(
            flag => flag,
            flag => (Flag)new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, off.Contains(flag) ? "off" : "on"));
}
