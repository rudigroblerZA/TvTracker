using System.Net;
using System.Text;

namespace TvTracker.Tests;

/// <summary>
/// Stands in for the network: every client it makes is answered by <paramref name="answer"/>, and each request is kept,
/// with its body, for the test to read. Given to a class as its <see cref="IHttpClientFactory"/>.
/// </summary>
public sealed class StandInHttp(Func<StandInHttp.Asked, HttpResponseMessage> answer) : IHttpClientFactory
{
    /// <param name="Body">The request's content as text; empty when it had none.</param>
    public sealed record Asked(HttpMethod Method, Uri Url, string Body, string? UserAgent);

    private readonly Func<Asked, HttpResponseMessage> answer = answer;
    private readonly List<Asked> asked = [];

    /// <summary>
    /// Every request so far, in order. A page asks for several things at once, so the list is copied under a lock.
    /// </summary>
    public IReadOnlyList<Asked> Requests
    {
        get
        {
            lock (asked)
            {
                return [.. asked];
            }
        }
    }

    /// <summary>
    /// The names clients were asked for, in order.
    /// </summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            lock (names)
            {
                return [.. names];
            }
        }
    }

    private readonly List<string> names = [];

    public HttpClient CreateClient(string name)
    {
        lock (names)
        {
            names.Add(name);
        }
        // An address to put a relative path on, as a host gives its named clients; a full URL is asked as it is.
        return new HttpClient(new Handler(this)) { BaseAddress = new Uri($"https://{(name.Length > 0 ? name : "stand-in")}.test/") };
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Page(string body, string type = "text/html", HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    private sealed class Handler(StandInHttp owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var asked = new Asked(request.Method, request.RequestUri!, body, request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null);
            lock (owner.asked)
            {
                owner.asked.Add(asked);
            }
            return owner.answer(asked);
        }
    }
}
