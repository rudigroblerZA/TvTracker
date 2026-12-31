using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// Which failed renewals sign the phone app out (<see cref="SignInRenewal"/>). The errors are those the client library
/// gave for each answer of the sign-in server.
/// </summary>
public sealed class SignInRenewalTests
{
    [Theory]
    [InlineData("invalid_grant")]
    [InlineData("invalid_client")]
    public void The_sign_in_server_saying_no_ends_the_sign_in(string error) => Assert.True(SignInRenewal.IsRefused(error));

    [Theory]
    [InlineData("Internal Server Error")]
    [InlineData("Bad Gateway")]
    [InlineData("Too Many Requests")]
    [InlineData("Not Found")]
    [InlineData("Connection reset by peer")]
    [InlineData("'<' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0.")]
    [InlineData("")]
    [InlineData(null)]
    public void A_server_in_trouble_or_a_dropped_connection_doesnt(string? error) => Assert.False(SignInRenewal.IsRefused(error));
}
