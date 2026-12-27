using System.Security.Claims;
using Microsoft.Extensions.Hosting;

namespace Catalog.UnitTests;

/// <summary>
/// Who may call the sync worker's internal APIs: a service signed in as the internal client. A person's token
/// is refused however valid, and so is another service account, such as a reporting job's.
/// </summary>
public class InternalCallerTests
{
    private static readonly string[] Internal = [IdentitySettings.InternalClient];

    private static ClaimsPrincipal Token(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Fact]
    public void The_internal_client_is_an_internal_caller() =>
        Assert.True(AuthenticationExtensions.IsInternalCaller(Token(("sub", "1"), ("azp", "tvtracker-internal"),
            ("client_id", "tvtracker-internal"), ("preferred_username", "service-account-tvtracker-internal")), Internal));

    [Fact]
    public void A_person_signed_in_through_any_client_is_not() =>
        Assert.False(AuthenticationExtensions.IsInternalCaller(Token(("sub", "demo"), ("azp", "tvtracker-internal"),
            ("preferred_username", "demo")), Internal));

    [Fact]
    public void The_internal_clients_service_account_is_known_by_its_exact_name_where_the_token_has_no_client_id() =>
        Assert.True(AuthenticationExtensions.IsInternalCaller(Token(("sub", "1"), ("azp", "tvtracker-internal"),
            ("preferred_username", "service-account-tvtracker-internal")), Internal));

    [Theory]
    [InlineData("service-account-tvtracker-internal", "tvtracker-web")]
    [InlineData("service-account-tvtracker-web", "tvtracker-web")]
    [InlineData("service-account-tvtracker-internal-2", "tvtracker-internal")]
    public void A_member_who_registered_a_name_like_a_service_accounts_is_not(string username, string client) =>
        Assert.False(AuthenticationExtensions.IsInternalCaller(Token(("sub", "member-1"), ("azp", client), ("preferred_username", username)), Internal));

    [Fact]
    public void Another_service_account_is_not() =>
        Assert.False(AuthenticationExtensions.IsInternalCaller(Token(("sub", "2"), ("azp", "tvtracker-reports"), ("client_id", "tvtracker-reports"),
            ("preferred_username", "service-account-tvtracker-reports")), Internal));
}
