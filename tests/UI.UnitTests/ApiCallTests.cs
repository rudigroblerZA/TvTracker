using System.Net;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// A page's call to the services: nothing to say when it goes through, the reason in words when the service or
/// the connection fails it, and a bug thrown on, not said to the member as if it were theirs to retry.
/// </summary>
public class ApiCallTests
{
    [Fact]
    public async Task A_call_that_goes_through_leaves_nothing_to_say()
    {
        var ran = false;

        Assert.Null(await ApiCall.TryAsync(() =>
        {
            ran = true;
            return Task.CompletedTask;
        }));
        Assert.True(ran);
    }

    [Fact]
    public async Task No_connection_a_refusal_and_a_session_that_has_ended_are_each_said_in_words()
    {
        Assert.Equal("Can't connect right now. Check your connection.", await ApiCall.TryAsync(() => throw new HttpRequestException("No route to host.")));
        Assert.Equal("Something went wrong on our side. Please try again.",
            await ApiCall.TryAsync(() => throw new HttpRequestException("500", null, HttpStatusCode.InternalServerError)));
        Assert.Equal("Your session has ended. Please sign in again.", await ApiCall.TryAsync(() => throw new SignInRequiredException()));
    }

    [Fact]
    public async Task A_refusal_with_a_reason_gives_the_services_reason()
    {
        var refused = new HttpRequestException("""409 {"detail":"That list already has this show."}""", null, HttpStatusCode.Conflict);

        Assert.Equal("That list already has this show.", await ApiCall.TryAsync(() => throw refused));
    }

    [Fact]
    public async Task Anything_else_is_a_bug_and_is_thrown_on() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApiCall.TryAsync(() => throw new InvalidOperationException("A bug.")));
}
