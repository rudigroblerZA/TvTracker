using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace Catalog.UnitTests;

/// <summary>
/// What a service's HTTP clients throw when the other side is down (<c>AddServiceDefaults</c>).
/// </summary>
public sealed class HttpDefaultsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Other(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(cancellationToken);
    }

    private static IHost Service(Func<CancellationToken, Task<HttpResponseMessage>> answer, Action<HttpStandardResilienceOptions> options)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddServiceDefaults();
        builder.Services.AddHttpClient("other", http => http.BaseAddress = new Uri("http://other.invalid/")).ConfigurePrimaryHttpMessageHandler(() => new Other(answer));
        builder.Services.PostConfigureAll<HttpStandardResilienceOptions>(o =>
        {
            o.Retry.ShouldHandle = _ => PredicateResult.False();
            options(o);
        });
        return builder.Build();
    }

    private static HttpClient Client(IHost host) => host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("other");

    [Fact]
    public async Task A_client_that_has_stopped_asking_fails_as_one_that_cannot_reach_the_other_side()
    {
        var asked = 0;
        using var host = Service(_ =>
        {
            asked++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }, o => o.CircuitBreaker.MinimumThroughput = 2);
        using var client = Client(host);
        for (var i = 0; i < 2; i++)
        {
            using var response = await client.GetAsync("", Ct);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("", Ct));

        Assert.Null(error.StatusCode);
        Assert.IsAssignableFrom<ExecutionRejectedException>(error.InnerException);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task So_does_one_that_ran_out_of_time_but_not_one_whose_caller_went_away()
    {
        using var host = Service(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }, o => o.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(200));
        using var client = Client(host);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("", Ct));
        Assert.IsAssignableFrom<ExecutionRejectedException>(error.InnerException);

        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("", gone.Token));
    }
}
