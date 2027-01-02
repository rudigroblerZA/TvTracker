using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;

namespace Catalog.UnitTests;

/// <summary>
/// What a service's HTTP clients send again when a call fails (<c>AddServiceDefaults</c>).
/// </summary>
public sealed class PostOnceTests
{
    private sealed class Other(Func<int, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public int Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(++Asked, cancellationToken);
    }

    private static Other Answering(HttpStatusCode first) => new((asked, _) =>
        Task.FromResult(new HttpResponseMessage(asked == 1 ? first : HttpStatusCode.OK)));

    private static Other Failing(Exception first) => new((asked, _) =>
        asked == 1 ? Task.FromException<HttpResponseMessage>(first) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

    private static async Task<HttpResponseMessage> SendAsync(Other other, string method, bool repeatable = false, Action<HttpStandardResilienceOptions>? options = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddServiceDefaults();
        var http = builder.Services.AddHttpClient("other");
        if (repeatable)
        {
            http.WithRepeatablePosts();
        }
        http.ConfigurePrimaryHttpMessageHandler(() => other);
        builder.Services.PostConfigureAll<HttpStandardResilienceOptions>(o =>
        {
            o.Retry.Delay = TimeSpan.FromMilliseconds(1);
            options?.Invoke(o);
        });
        using var host = builder.Build();
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("other");
        using var request = new HttpRequestMessage(new HttpMethod(method), "http://other.invalid/") { Content = new StringContent("a comment") };
        return await client.SendAsync(request, Ct);
    }

    [Theory]
    [InlineData("POST", HttpStatusCode.InternalServerError, 1)]
    [InlineData("POST", HttpStatusCode.ServiceUnavailable, 1)]
    [InlineData("POST", HttpStatusCode.RequestTimeout, 1)]
    [InlineData("PATCH", HttpStatusCode.BadGateway, 1)]
    // Turned away, so not done.
    [InlineData("POST", HttpStatusCode.TooManyRequests, 2)]
    // The same done twice.
    [InlineData("GET", HttpStatusCode.BadGateway, 2)]
    [InlineData("PUT", HttpStatusCode.BadGateway, 2)]
    [InlineData("DELETE", HttpStatusCode.BadGateway, 2)]
    public async Task Only_what_can_be_done_twice_is_sent_again(string method, HttpStatusCode first, int asked)
    {
        var other = Answering(first);

        using var response = await SendAsync(other, method);

        Assert.Equal((asked, asked == 1 ? first : HttpStatusCode.OK), (other.Asked, response.StatusCode));
    }

    [Fact]
    public async Task A_post_whose_answer_was_lost_is_not_sent_again()
    {
        var other = Failing(new HttpRequestException(HttpRequestError.ResponseEnded));

        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(other, "POST"));

        Assert.Equal(1, other.Asked);
    }

    [Fact]
    public async Task One_that_found_no_connection_is()
    {
        var other = Failing(new HttpRequestException(HttpRequestError.ConnectionError));

        using var response = await SendAsync(other, "POST");

        Assert.Equal((2, HttpStatusCode.OK), (other.Asked, response.StatusCode));
    }

    [Fact]
    public async Task A_post_that_is_only_slow_is_waited_for()
    {
        var other = new Other(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(600), ct);
            return new HttpResponseMessage(HttpStatusCode.Created);
        });

        using var response = await SendAsync(other, "POST", options: o => o.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(100));

        Assert.Equal((1, HttpStatusCode.Created), (other.Asked, response.StatusCode));
    }

    [Fact]
    public async Task But_not_for_ever()
    {
        var other = new Other(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(other, "POST", options: o =>
        {
            o.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(100);
            o.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(300);
        }));

        Assert.Equal(1, other.Asked);
    }

    [Fact]
    public async Task A_client_can_say_that_its_posts_may_be_repeated()
    {
        var other = Answering(HttpStatusCode.BadGateway);

        using var response = await SendAsync(other, "POST", repeatable: true);

        Assert.Equal((2, HttpStatusCode.OK), (other.Asked, response.StatusCode));
    }
}
