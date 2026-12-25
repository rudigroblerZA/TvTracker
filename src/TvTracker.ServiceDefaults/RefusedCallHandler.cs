using Polly;

namespace TvTracker;

/// <summary>
/// A call the resilience handler gave up on (its circuit open, its time run out) fails as an
/// <see cref="HttpRequestException"/> with no status, as one that never got through does, so a caller has one kind of
/// "couldn't be reached" to catch. What the handler threw is the inner exception. Outside every other handler.
/// </summary>
internal sealed class RefusedCallHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (ExecutionRejectedException ex)
        {
            throw new HttpRequestException($"{request.RequestUri?.Host} can't be reached: {ex.Message}", ex);
        }
    }
}
