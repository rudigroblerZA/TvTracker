using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using WebApp.Services;

namespace WebApp.UnitTests;

/// <summary>
/// What the web app's calls to the services send again when one fails: as every service's, but for a visitor's rate limit.
/// </summary>
public sealed class VisitorRateLimitsTests
{
    private sealed class Service(HttpStatusCode first) : HttpMessageHandler
    {
        public int Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(++Asked == 1 ? first : HttpStatusCode.OK));
    }

    [Theory]
    [InlineData("GET", HttpStatusCode.TooManyRequests, 1)]
    [InlineData("POST", HttpStatusCode.TooManyRequests, 1)]
    [InlineData("GET", HttpStatusCode.ServiceUnavailable, 2)]
    // A comment that may have been saved isn't posted a second time.
    [InlineData("POST", HttpStatusCode.ServiceUnavailable, 1)]
    public async Task A_call_is_sent_again_only_when_that_does_no_harm(string method, HttpStatusCode first, int asked)
    {
        var service = new Service(first);
        var builder = Host.CreateApplicationBuilder();
        builder.AddServiceDefaults();
        builder.Services.AddHttpClient("catalog").ConfigurePrimaryHttpMessageHandler(() => service);
        builder.Services.PostConfigureAll<HttpStandardResilienceOptions>(VisitorRateLimits.LeaveToTheVisitor);
        builder.Services.PostConfigureAll<HttpStandardResilienceOptions>(o => o.Retry.Delay = TimeSpan.FromMilliseconds(1));
        using var host = builder.Build();
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("catalog");

        using var request = new HttpRequestMessage(new HttpMethod(method), "http://catalog.invalid/");
        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(asked, service.Asked);
    }
}
