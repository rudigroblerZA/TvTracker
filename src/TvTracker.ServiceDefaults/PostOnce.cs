using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace TvTracker;

/// <summary>
/// The retries every HTTP client has (<c>AddServiceDefaults</c>), without doing anything twice: a POST that failed may
/// have been carried out all the same, its answer lost or late, and sent again it is a second comment or click.
/// <list type="bullet">
/// <item><b>Sent once:</b> a POST or PATCH isn't retried, whatever went wrong, unless it surely wasn't carried out:
/// there was no connection to send it on, or it was turned away by a rate limit (429).</item>
/// <item><b>Waited for longer:</b> its one try has the whole time the tries of another request share (30 s), not the 10 s
/// of each. Given up on sooner, one that was only slow would read as failed, and be made again by hand.</item>
/// <item><b>The rest</b> (GET, PUT, DELETE) come to the same done twice, and are retried as ever.</item>
/// </list>
/// A client whose POSTs can be repeated says so with <c>WithRepeatablePosts()</c>. One that changes what is retried keeps
/// what <c>Retry.ShouldHandle</c> was and asks it too.
/// </summary>
internal static class PostOnce
{
    public static void Configure(HttpStandardResilienceOptions options)
    {
        var retried = options.Retry.ShouldHandle;
        options.Retry.ShouldHandle = args =>
            IsRepeatable(args.Context) || WasNotCarriedOut(args.Outcome) ? retried(args) : PredicateResult.False();
        options.AttemptTimeout.TimeoutGenerator = args => ValueTask.FromResult(
            IsRepeatable(args.Context) ? options.AttemptTimeout.Timeout : options.TotalRequestTimeout.Timeout);
    }

    private static bool IsRepeatable(ResilienceContext context) =>
        context.GetRequestMessage()?.Method is not { } method || (method != HttpMethod.Post && method != HttpMethod.Patch);

    private static bool WasNotCarriedOut(Outcome<HttpResponseMessage> outcome) =>
        outcome.Result?.StatusCode == HttpStatusCode.TooManyRequests
        || outcome.Exception is HttpRequestException
        {
            HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
        };
}
