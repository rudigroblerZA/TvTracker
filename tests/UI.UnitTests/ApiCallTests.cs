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
        Assert.Equal("Can't connect right now. Check your connection, or try again in a moment.", await ApiCall.TryAsync(() => throw new HttpRequestException("No route to host.")));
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

    [Fact]
    public async Task An_optional_call_that_goes_through_says_so()
    {
        var ran = false;

        Assert.True(await ApiCall.OptionalAsync(() =>
        {
            ran = true;
            return Task.CompletedTask;
        }));
        Assert.True(ran);
        Assert.Equal("Friends", await ApiCall.OptionalAsync(() => Task.FromResult<string?>("Friends")));
    }

    [Fact]
    public async Task An_optional_call_the_service_or_the_connection_fails_is_left_out_without_a_word()
    {
        Assert.False(await ApiCall.OptionalAsync(() => throw new HttpRequestException("No route to host.")));
        Assert.False(await ApiCall.OptionalAsync(() => throw new HttpRequestException("500", null, HttpStatusCode.InternalServerError)));
        Assert.False(await ApiCall.OptionalAsync(() => throw new SignInRequiredException()));
        Assert.Null(await ApiCall.OptionalAsync(Task<string?> () => throw new HttpRequestException("No route to host.")));
        Assert.Null(await ApiCall.OptionalAsync(Task<string?> () => throw new SignInRequiredException()));
    }

    [Fact]
    public async Task A_bug_in_an_optional_call_is_thrown_on_all_the_same()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApiCall.OptionalAsync(() => throw new InvalidOperationException("A bug.")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ApiCall.OptionalAsync(Task<string?> () => throw new InvalidOperationException("A bug.")));
    }

    [Fact]
    public async Task What_a_page_is_about_comes_with_nothing_to_say_when_it_loads()
    {
        var (value, error) = await ApiCall.LoadAsync(() => Task.FromResult<string?>("the page"), "Not available.");

        Assert.Equal("the page", value);
        Assert.Null(error);
    }

    [Fact]
    public async Task A_service_with_nothing_to_give_is_said_and_not_waited_on()
    {
        var (value, error) = await ApiCall.LoadAsync(() => Task.FromResult<string?>(null), "Not available.");

        Assert.Null(value);
        Assert.Equal("Not available.", error);
    }

    [Fact]
    public async Task A_load_that_fails_gives_the_reason_and_no_answer()
    {
        var (value, error) = await ApiCall.LoadAsync<string>(() => throw new HttpRequestException("No route to host."), "Not available.");

        Assert.Null(value);
        Assert.Equal("Can't connect right now. Check your connection, or try again in a moment.", error);
    }

    [Fact]
    public async Task A_bug_in_a_load_is_thrown_on()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApiCall.LoadAsync<string>(() => throw new InvalidOperationException("A bug."), "Not available."));
    }
}
