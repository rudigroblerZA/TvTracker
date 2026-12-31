using Microsoft.Extensions.Time.Testing;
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

/// <summary>
/// The phone app's renewals while the sign-in server is slow or silent (<see cref="SharedRenewal{T}"/>).
/// </summary>
public sealed class SharedRenewalTests
{
    private readonly FakeTimeProvider clock = new();
    private readonly TaskCompletionSource<string> server = new();
    private int asked;

    private SharedRenewal<string> New() => new(clock);

    private Task<string> Ask()
    {
        asked++;
        return server.Task;
    }

    [Fact]
    public async Task Calls_that_come_together_share_one_renewal()
    {
        var renewal = New();
        Task<string>[] calls = [renewal.RunAsync(Ask), renewal.RunAsync(Ask), renewal.RunAsync(Ask)];

        server.SetResult("new");

        Assert.Equal(["new", "new", "new"], await Task.WhenAll(calls));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_server_that_doesnt_answer_holds_a_page_up_once_and_its_late_answer_still_counts()
    {
        var renewal = New();
        Task<string>[] calls = [renewal.RunAsync(Ask), renewal.RunAsync(Ask)];

        clock.Advance(SharedRenewal<string>.Wait);

        foreach (var call in calls)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => call);
        }
        // At once, without waiting again.
        var next = renewal.RunAsync(Ask);
        Assert.True(next.IsCompleted);
        await Assert.ThrowsAsync<HttpRequestException>(() => next);

        // The first renewal was left running, and is the one waited for after the pause.
        clock.Advance(SharedRenewal<string>.Pause);
        var later = renewal.RunAsync(Ask);
        server.SetResult("late");
        Assert.Equal("late", await later);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task After_a_failure_it_is_tried_again_once_the_pause_is_over()
    {
        var renewal = New();
        await Assert.ThrowsAsync<HttpRequestException>(() => renewal.RunAsync(() => Task.FromException<string>(new HttpRequestException("Bad Gateway"))));
        await Assert.ThrowsAsync<HttpRequestException>(() => renewal.RunAsync(Ask));
        Assert.Equal(0, asked);

        clock.Advance(SharedRenewal<string>.Pause);
        server.SetResult("new");

        Assert.Equal("new", await renewal.RunAsync(Ask));
    }
}
