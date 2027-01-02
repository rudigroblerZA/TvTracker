using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace TvTracker;

/// <summary>
/// The app's admins and moderators: whoever's token carries the Keycloak realm role for it. One rule for Identity,
/// Catalog and Financials, so they can't disagree about who is one. Never by username: that is the member's to choose
/// when they register. Identity.API makes the roles and gives its own admin account the first; the rest are given in
/// Keycloak (README, Making someone else an admin), and count from the person's next token.
/// </summary>
public static class AppAdmins
{
    /// <summary>
    /// The realm role that makes an account an app admin (who is a moderator too).
    /// </summary>
    public const string AdminRole = "tvtracker-admin";

    /// <summary>
    /// The realm role that makes an account a moderator.
    /// </summary>
    public const string ModeratorRole = "tvtracker-moderator";

    /// <summary>
    /// The claim Keycloak lists an account's realm roles in: <c>{"roles":["…"]}</c>.
    /// </summary>
    public const string RolesClaim = "realm_access";

    public static bool Is(ClaimsPrincipal user) => HasRole(user, AdminRole);

    public static bool IsModerator(ClaimsPrincipal user) => Is(user) || HasRole(user, ModeratorRole);

    /// <summary>
    /// Answers 404 to anyone but an admin, as if the endpoint didn't exist.
    /// </summary>
    public static TBuilder RequireAppAdmin<TBuilder>(this TBuilder endpoints) where TBuilder : IEndpointConventionBuilder =>
        endpoints.Require(Is);

    /// <summary>
    /// Answers 404 to anyone but a moderator (<see cref="IsModerator"/>), as if the endpoint didn't exist.
    /// </summary>
    public static TBuilder RequireAppModerator<TBuilder>(this TBuilder endpoints) where TBuilder : IEndpointConventionBuilder =>
        endpoints.Require(IsModerator);

    private static TBuilder Require<TBuilder>(this TBuilder endpoints, Func<ClaimsPrincipal, bool> allowed) where TBuilder : IEndpointConventionBuilder =>
        endpoints.AddEndpointFilter(async (context, next) =>
            allowed(context.HttpContext.User) ? await next(context) : TypedResults.NotFound());

    private static bool HasRole(ClaimsPrincipal user, string role)
    {
        if (user.FindFirstValue(RolesClaim) is not { Length: > 0 } access)
        {
            return false;
        }
        try
        {
            using var json = JsonDocument.Parse(access);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("roles", out var roles)
                && roles.ValueKind == JsonValueKind.Array
                && roles.EnumerateArray().Any(r => r.ValueKind == JsonValueKind.String && r.ValueEquals(role));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
