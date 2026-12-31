using System.Net;
using System.Security.Claims;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using TvTracker.Tests;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// A page rendered as a host renders it: the UI's own services (<see cref="UiServiceCollectionExtensions.AddTvTrackerUi"/>),
/// with the network, the sign-in, the flags and the device stood in for. A test says what the services answer
/// (<see cref="Service"/>), who is signed in and which flags are on, then renders the page and reads it.
/// <list type="bullet">
/// <item><b>Flags</b> are all off unless named in <see cref="FlagsOn"/>, so a page shows only what the test is
/// about, not every panel a flag adds to it.</item>
/// <item><b>What isn't answered</b> is a 404 for a read (the clients read that as "nothing") and a 204 for a
/// change.</item>
/// </list>
/// </summary>
public abstract class PageTests : BunitContext, IAsyncLifetime
{
    private readonly BunitAuthorizationContext auth;

    /// <summary>The app's layout round a page: a line of text unless the test brings its own.</summary>
    protected IRenderedComponent<TvTracker.UI.Layout.MainLayout> Layout(RenderFragment? body = null) =>
        Render<TvTracker.UI.Layout.MainLayout>(p => p.Add(l => l.Body, body ?? (b => b.AddMarkupContent(0, "<p>A page</p>"))));

    protected PageTests()
    {
        Services.AddTvTrackerUi(name => new Uri($"https://{name}.test/"), "Couch Club");
        Services.AddSingleton<IHttpClientFactory>(Service.Http);
        Services.AddSingleton<IAccessTokenProvider>(new Tokens { Token = "a-token" });
        Services.AddSingleton<IPlatformServices>(Device);
        Services.AddSingleton<IBillingService>(Store);
        Services.AddSingleton<IAuthActions>(Account);
        auth = AddAuthorization();
        // The theme, local times and the like ask the browser; none of it is what these tests read.
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    /// <summary>
    /// The flag client is made here, ahead of the test: making it waits on OpenFeature, which a service factory
    /// run by the renderer can't do.
    /// </summary>
    public async ValueTask InitializeAsync() =>
        Services.AddSingleton(await new Flagd { IsOn = (flag, _) => FlagsOn.Contains(flag) }.ClientAsync());

    protected Service Service { get; } = new();

    protected Device Device { get; } = new();

    protected AppStore Store { get; } = new();

    protected NoSignIn Account { get; } = new();

    protected PhoneStorage Phone { get; } = new();

    protected HashSet<string> FlagsOn { get; } = [];

    protected ConnectionState Connection => Services.GetRequiredService<ConnectionState>();

    protected void SignIn(string userId = "ann") => auth.SetAuthorized(userId).SetClaims(new Claim("sub", userId));

    /// <summary>
    /// What an element says, as a reader takes it in: its text with every run of white space as one space.
    /// </summary>
    protected static string Text(IElement element) =>
        string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// <see cref="Text"/> without what is there for the eye alone: posters and anything hidden from a screen reader.
    /// </summary>
    protected static string Words(IElement element) => string.Join(' ', element.Descendants<IText>()
        .Where(t => t.ParentElement!.Closest("[aria-hidden=true], .poster") is null)
        .Select(t => string.Join(' ', t.Data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        .Where(t => t.Length > 0));

    protected static List<string> Texts<TPage>(IRenderedComponent<TPage> cut, string selector) where TPage : IComponent =>
        [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The error notices on the page.
    /// </summary>
    protected static List<string> Alerts<TPage>(IRenderedComponent<TPage> cut) where TPage : IComponent =>
        Texts(cut, "[role=alert] span");

    /// <summary>
    /// Renders as the phone app does, with its offline store; called before the page is rendered.
    /// </summary>
    protected void OnThePhone() => Services.AddSingleton<IOfflineStore>(Phone);
}

/// <summary>
/// The host's sign-in, which no page test goes through: who is signed in is set by <c>SignIn</c>. It counts the
/// times a page signed the member out.
/// </summary>
public sealed class NoSignIn : IAuthActions
{
    /// <summary>Where the last sign-in asked for would come back to.</summary>
    public string? ReturnUrl { get; private set; }

    public Task SignInAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;
        return Task.CompletedTask;
    }

    public int SignedOut { get; private set; }

    public Task SignOutAsync()
    {
        SignedOut++;
        return Task.CompletedTask;
    }
}

/// <summary>
/// The services behind the gateway, as one stand-in: what each path answers, whether there is a connection, and
/// what was asked. A path is its client and its route, "tracking/api/v1/up-next"; given without a query it answers
/// whatever the query.
/// </summary>
public sealed class Service
{
    private readonly List<(HttpMethod Method, string Path, Func<StandInHttp.Asked, HttpResponseMessage> Answer)> routes = [];

    public Service() => Http = new StandInHttp(Answer);

    public StandInHttp Http { get; }

    /// <summary>
    /// No connection: every call fails as one does without a network.
    /// </summary>
    public bool Unreachable { get; set; }

    public static HttpResponseMessage Json(object answer) => StandInHttp.Json(JsonSerializer.Serialize(answer, ApiClientBase.JsonOptions));

    /// <summary>
    /// What a read of <paramref name="path"/> answers from now on, replacing an earlier answer.
    /// </summary>
    public void Get(string path, object answer) => On(HttpMethod.Get, path, _ => Json(answer));

    public void On(HttpMethod method, string path, Func<StandInHttp.Asked, HttpResponseMessage> answer)
    {
        lock (routes)
        {
            routes.Insert(0, (method, path, answer));
        }
    }

    public void Fails(HttpMethod method, string path, HttpStatusCode status = HttpStatusCode.InternalServerError) =>
        On(method, path, _ => new HttpResponseMessage(status));

    /// <summary>
    /// Every call so far as "METHOD client/route", in order.
    /// </summary>
    public IReadOnlyList<string> Calls => [.. Http.Requests.Select(r => $"{r.Method} {PathOf(r, withQuery: false)}")];

    /// <summary>
    /// The bodies sent to <paramref name="path"/> with <paramref name="method"/>, in order.
    /// </summary>
    public IReadOnlyList<string> Sent(HttpMethod method, string path) =>
        [.. Http.Requests.Where(r => r.Method == method && PathOf(r, withQuery: false) == path).Select(r => r.Body)];

    /// <summary>
    /// The queries the reads of <paramref name="path"/> came with, in order, each without its "?".
    /// </summary>
    public IReadOnlyList<string> Queries(string path) =>
        [.. Http.Requests.Where(r => r.Method == HttpMethod.Get && PathOf(r, withQuery: false) == path).Select(r => r.Url.Query.TrimStart('?'))];

    private static string PathOf(StandInHttp.Asked asked, bool withQuery) =>
        $"{asked.Url.Host.Split('.')[0]}{(withQuery ? asked.Url.PathAndQuery : asked.Url.AbsolutePath)}";

    private HttpResponseMessage Answer(StandInHttp.Asked asked)
    {
        if (Unreachable)
        {
            throw new HttpRequestException("No route to host.");
        }
        Func<StandInHttp.Asked, HttpResponseMessage>? answer;
        lock (routes)
        {
            answer = routes.FirstOrDefault(r => r.Method == asked.Method
                && r.Path == PathOf(asked, withQuery: r.Path.Contains('?', StringComparison.Ordinal))).Answer;
        }
        return answer?.Invoke(asked) ?? new HttpResponseMessage(asked.Method == HttpMethod.Get ? HttpStatusCode.NotFound : HttpStatusCode.NoContent);
    }
}

/// <summary>
/// The services, with the requests whose path or query has <paramref name="held"/> answered only once
/// <paramref name="release"/> is done, for a test to read a page while one is under way. <paramref name="answered"/>
/// is set once one of them has been answered.
/// </summary>
internal sealed class Holding(StandInHttp services, string held, Task release, TaskCompletionSource? answered = null) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
        var to = services.CreateClient(name);
        return new HttpClient(new Waiting(to, held, release, answered)) { BaseAddress = to.BaseAddress };
    }

    private sealed class Waiting(HttpClient to, string held, Task release, TaskCompletionSource? answered) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // A request is sent once: the stand-in is handed a copy.
            using var copy = new HttpRequestMessage(request.Method, request.RequestUri);
            if (request.Content is not null)
            {
                copy.Content = new StringContent(await request.Content.ReadAsStringAsync(cancellationToken), Encoding.UTF8, "application/json");
            }
            var response = await to.SendAsync(copy, cancellationToken);
            if (request.RequestUri!.PathAndQuery.Contains(held, StringComparison.Ordinal))
            {
                await release.WaitAsync(cancellationToken);
                answered?.TrySetResult();
            }
            return response;
        }
    }
}
