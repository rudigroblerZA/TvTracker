using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace WebApp.Services;

/// <summary>
/// Services rate limit per visitor (the UI forwards each browser's IP), so a 429 is one visitor's answer, not a sign the
/// service is down. It isn't retried (every retry spends another of their requests) and doesn't trip the circuit
/// breaker, which this process shares across all visitors and which, once open, fails everyone's calls. What else is
/// retried stays as every service has it.
/// </summary>
public static class VisitorRateLimits
{
    public static void LeaveToTheVisitor(HttpStandardResilienceOptions options)
    {
        var (retried, counted) = (options.Retry.ShouldHandle, options.CircuitBreaker.ShouldHandle);
        options.Retry.ShouldHandle = args => IsRateLimited(args.Outcome) ? PredicateResult.False() : retried(args);
        options.CircuitBreaker.ShouldHandle = args => IsRateLimited(args.Outcome) ? PredicateResult.False() : counted(args);
    }

    private static bool IsRateLimited(Outcome<HttpResponseMessage> outcome) => outcome.Result?.StatusCode == HttpStatusCode.TooManyRequests;
}
