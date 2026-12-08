using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Identity.API.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Identity.UnitTests;

/// <summary>
/// Keycloak, as far as these tests go: it gives a token to whoever asks (<see cref="RealmToken"/> for the app's realm,
/// <see cref="MasterToken"/> for the master realm), answers what a test told it to for a method and address, and keeps
/// every request. Anything else it hasn't been told about is 404 for a GET and 204 for a change.
/// </summary>
internal sealed class FakeKeycloak : HttpMessageHandler
{
    public const string Url = "http://keycloak.test";
    public const string RealmToken = "realm-token";
    public const string MasterToken = "master-token";

    /// <summary>
    /// The admin API's address for the app's realm, as a path.
    /// </summary>
    public const string Realm = "/admin/realms/tvtracker";

    public const string RealmTokens = "/realms/tvtracker/protocol/openid-connect/token";
    public const string MasterTokens = "/realms/master/protocol/openid-connect/token";

    /// <param name="Url">The path and query, escaped as it was sent.</param>
    /// <param name="Authorization">The whole header; null without one.</param>
    /// <param name="Body">The content as text; empty when there was none.</param>
    public sealed record Asked(string Method, string Url, string? Authorization, string Body);

    private readonly List<(string Method, string Url, Queue<(HttpStatusCode Status, string? Body)> Answers)> answers = [];
    private readonly List<Asked> requests = [];

    /// <summary>
    /// Every request so far, in order, the ones for a token included.
    /// </summary>
    public IReadOnlyList<Asked> Requests => requests;

    /// <summary>
    /// The admin API calls so far ("PUT /admin/realms/tvtracker"), without the requests for a token.
    /// </summary>
    public IReadOnlyList<string> Calls => [.. requests.Where(r => !IsToken(r.Url)).Select(r => $"{r.Method} {r.Url}")];

    /// <summary>
    /// The one request made with this method to this address; fails the test when there are none or several.
    /// </summary>
    public Asked Single(HttpMethod method, string url) => Assert.Single(requests, r => r.Method == method.Method && r.Url == url);

    /// <summary>
    /// What a request with this method to this path and query is answered. Said again for the same request, the
    /// answers are given in turn, and the last one from then on.
    /// </summary>
    public FakeKeycloak On(HttpMethod method, string url, string? json = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        var known = answers.FirstOrDefault(a => a.Method == method.Method && a.Url == url);
        if (known.Answers is null)
        {
            known = (method.Method, url, new Queue<(HttpStatusCode, string?)>());
            answers.Add(known);
        }
        known.Answers.Enqueue((status, json));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.PathAndQuery;
        Assert.StartsWith(Url, request.RequestUri.AbsoluteUri, StringComparison.Ordinal);
        requests.Add(new Asked(request.Method.Method, url, request.Headers.Authorization?.ToString(),
            request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));

        var told = answers.FirstOrDefault(a => a.Method == request.Method.Method && a.Url == url).Answers;
        if (told is not null)
        {
            var (status, body) = told.Count > 1 ? told.Dequeue() : told.Peek();
            return Answer(status, body);
        }
        return url switch
        {
            RealmTokens => Answer(HttpStatusCode.OK, $$"""{"access_token":"{{RealmToken}}"}"""),
            MasterTokens => Answer(HttpStatusCode.OK, $$"""{"access_token":"{{MasterToken}}"}"""),
            _ => Answer(request.Method == HttpMethod.Get ? HttpStatusCode.NotFound : HttpStatusCode.NoContent, null)
        };
    }

    private static bool IsToken(string url) => url.EndsWith("/token", StringComparison.Ordinal);

    private static HttpResponseMessage Answer(HttpStatusCode status, string? json) =>
        json is null ? new HttpResponseMessage(status) : new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>
    /// The admin client over this Keycloak, with the service account's secret set and whatever else
    /// <paramref name="settings"/> names (a null value takes a setting away).
    /// </summary>
    public KeycloakAdminClient Client(params (string Key, string? Value)[] settings) => new(new HttpClient(this), Configuration(settings),
        NullLogger<KeycloakAdminClient>.Instance);

    public static IConfiguration Configuration(params (string Key, string? Value)[] settings)
    {
        var all = new Dictionary<string, string?> { ["Identity:Url"] = Url, ["Identity:AdminClientSecret"] = "service-secret" };
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }
        return new ConfigurationBuilder().AddInMemoryCollection(all.Where(s => s.Value is not null)).Build();
    }

    /// <summary>
    /// Fails unless <paramref name="actual"/> is the same JSON as <paramref name="expected"/>, whatever the order of
    /// its properties.
    /// </summary>
    public static void AssertJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"Expected {expected}\nbut was  {actual}");
}
