using System.Net;
using TvTracker.Tests;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// What every typed API client shares (<see cref="ApiClientBase"/>): the token and address sent, what the answers
/// become, waiting out a rate limit, and on the phone the last answer served and a change queued while offline.
/// </summary>
public class ApiClientTests
{
    private sealed record Show(string Title);

    private sealed class Client(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
    {
        public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(10);

        protected override TimeSpan ReadWait => Wait;

        public Task<Show?> GetShowAsync(bool cacheForOffline = false, bool slow = false, CancellationToken? ct = null) =>
            GetAsync<Show>("catalog", "api/v1/shows/1", ct ?? Ct, cacheForOffline, slow: slow);

        public Task<Show?> RenameAsync(string title, bool queueIfOffline = false) =>
            SendAsync<Show>("catalog", HttpMethod.Put, "api/v1/shows/1", new Show(title), Ct, queueIfOffline);
    }

    private readonly Tokens tokens = new();
    private readonly PhoneStorage phone = new();
    private readonly ConnectionState connection = new();
    private readonly ClientInfo info = new();

    private (Client Client, StandInHttp Http) With(Func<StandInHttp.Asked, HttpResponseMessage> answer, bool onThePhone = false)
    {
        var http = new StandInHttp(answer);
        return (new Client(http, tokens, onThePhone ? phone : new OnlineOnly(), connection, info), http);
    }

    /// <summary>
    /// A service that takes <paramref name="delay"/> to answer, and a client that waits a moment for a read.
    /// </summary>
    private Client WithSlowService(TimeSpan delay, bool onThePhone = false) =>
        new(new SlowHttp(delay), tokens, onThePhone ? phone : new OnlineOnly(), connection, info) { Wait = TimeSpan.FromMilliseconds(50) };

    private sealed class SlowHttp(TimeSpan delay) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://slow.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return Friends;
        }
    }

    [Fact]
    public async Task A_read_a_service_never_answers_fails_as_one_that_cant_connect()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => WithSlowService(Timeout.InfiniteTimeSpan).GetShowAsync());

        Assert.Null(ex.StatusCode);
    }

    [Fact]
    public async Task On_the_phone_a_read_a_service_never_answers_shows_what_was_saved()
    {
        await With(_ => Friends, onThePhone: true).Client.GetShowAsync(cacheForOffline: true);

        Assert.Equal(new Show("Friends"), await WithSlowService(Timeout.InfiniteTimeSpan, onThePhone: true).GetShowAsync(cacheForOffline: true));
        Assert.True(connection.IsOffline);
    }

    [Fact]
    public async Task A_change_and_a_read_known_to_be_slow_are_waited_for()
    {
        var client = WithSlowService(TimeSpan.FromMilliseconds(300));

        Assert.Equal(new Show("Friends"), await client.RenameAsync("Friends"));
        Assert.Equal(new Show("Friends"), await client.GetShowAsync(slow: true));
    }

    [Fact]
    public async Task A_page_that_is_left_while_waiting_isnt_told_the_service_is_down()
    {
        using var left = new CancellationTokenSource(TimeSpan.FromMilliseconds(10));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithSlowService(Timeout.InfiniteTimeSpan).GetShowAsync(slow: true, ct: left.Token));
    }

    private static HttpResponseMessage Friends => StandInHttp.Json("""{"title":"Friends"}""");

    private static HttpResponseMessage TooMany(int? retryAfterSeconds = 0)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfterSeconds is { } seconds)
        {
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        }
        return response;
    }

    private static HttpResponseMessage NoNetwork() => throw new HttpRequestException("No route to host.");

    [Fact]
    public async Task An_answer_is_read_as_json_whatever_the_case_of_its_names()
    {
        var (client, http) = With(_ => Friends);

        Assert.Equal(new Show("Friends"), await client.GetShowAsync());
        Assert.Equal((HttpMethod.Get, "/api/v1/shows/1", "catalog"), (http.Requests[0].Method, http.Requests[0].Url.PathAndQuery, http.Names[0]));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task Nothing_there_is_null_not_an_error(HttpStatusCode status)
    {
        var (client, _) = With(_ => new HttpResponseMessage(status));

        Assert.Null(await client.GetShowAsync());
        Assert.Null(await client.RenameAsync("Friends"));
    }

    [Fact]
    public async Task A_change_sends_its_body_as_json_and_returns_the_answer()
    {
        var (client, http) = With(_ => Friends);

        Assert.Equal(new Show("Friends"), await client.RenameAsync("Freinds"));
        Assert.Equal((HttpMethod.Put, """{"title":"Freinds"}"""), (http.Requests[0].Method, http.Requests[0].Body));
    }

    [Fact]
    public async Task A_session_that_has_ended_asks_for_sign_in_on_a_read_and_on_a_change()
    {
        var (client, _) = With(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await Assert.ThrowsAsync<SignInRequiredException>(() => client.GetShowAsync());
        await Assert.ThrowsAsync<SignInRequiredException>(() => client.RenameAsync("Friends"));
    }

    [Fact]
    public async Task A_refusal_carries_its_status_and_what_the_service_said_cut_to_a_thousand_characters()
    {
        var (client, _) = With(_ => StandInHttp.Json($$"""{"detail":"{{new string('x', 2000)}}"}""", HttpStatusCode.Conflict));

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.RenameAsync("Friends"));

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.StartsWith("409 Conflict: {\"detail\":\"xxx", refused.Message);
        Assert.Equal("409 Conflict: ".Length + 1000, refused.Message.Length);
    }

    [Fact]
    public async Task The_token_and_the_browsers_address_go_with_a_request_when_there_are_any()
    {
        var seen = new List<(string? Authorization, string? ForwardedFor)>();
        var http = new HttpClientFactoryReadingHeaders(seen);
        var client = new Client(http, tokens, new OnlineOnly(), connection, info);

        await client.GetShowAsync();
        tokens.Token = "abc";
        info.Address = "203.0.113.9";
        await client.GetShowAsync();

        Assert.Equal([(null, null), ("Bearer abc", "203.0.113.9")], seen);
    }

    private sealed class HttpClientFactoryReadingHeaders(List<(string?, string?)> seen) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(seen)) { BaseAddress = new Uri("https://catalog.example/") };

        private sealed class Handler(List<(string?, string?)> seen) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                seen.Add((request.Headers.Authorization?.ToString(), request.Headers.TryGetValues("X-Forwarded-For", out var values) ? values.Single() : null));
                return Task.FromResult(Friends);
            }
        }
    }

    [Fact]
    public async Task A_rate_limited_change_waits_as_told_and_is_sent_again()
    {
        var answers = new Queue<HttpResponseMessage>([TooMany(), TooMany(), Friends]);
        var (client, http) = With(_ => answers.Dequeue());

        Assert.Equal(new Show("Friends"), await client.RenameAsync("Friends"));
        Assert.Equal(3, http.Requests.Count);
        // The body goes each time, not only the first.
        Assert.All(http.Requests, r => Assert.Equal("""{"title":"Friends"}""", r.Body));
    }

    [Fact]
    public async Task A_change_still_rate_limited_after_its_retries_fails()
    {
        var (client, http) = With(_ => TooMany());

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.RenameAsync("Friends"));

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(1 + ApiClientBase.RateLimitRetries, http.Requests.Count);
    }

    [Fact]
    public async Task A_rate_limited_read_fails_at_once_and_so_does_a_change_told_to_wait_too_long_or_not_told()
    {
        var (reading, read) = With(_ => TooMany());
        await Assert.ThrowsAsync<HttpRequestException>(() => reading.GetShowAsync());
        Assert.Single(read.Requests);

        var (waitingLong, longWait) = With(_ => TooMany(retryAfterSeconds: 31));
        await Assert.ThrowsAsync<HttpRequestException>(() => waitingLong.RenameAsync("Friends"));
        Assert.Single(longWait.Requests);

        var (untold, noHeader) = With(_ => TooMany(retryAfterSeconds: null));
        await Assert.ThrowsAsync<HttpRequestException>(() => untold.RenameAsync("Friends"));
        Assert.Single(noHeader.Requests);
    }

    [Fact]
    public async Task On_the_phone_the_last_answer_is_served_while_offline_and_the_banner_follows_the_connection()
    {
        var online = true;
        var (client, _) = With(_ => online ? Friends : NoNetwork(), onThePhone: true);
        var changes = 0;
        connection.Changed += () => changes++;

        await client.GetShowAsync(cacheForOffline: true);
        Assert.False(connection.IsOffline);

        online = false;
        Assert.Equal(new Show("Friends"), await client.GetShowAsync(cacheForOffline: true));
        Assert.True(connection.IsOffline);

        online = true;
        await client.GetShowAsync(cacheForOffline: true);
        Assert.False(connection.IsOffline);
        // Told once when it went and once when it came back, not on every call.
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Offline_with_nothing_kept_or_for_a_read_that_isnt_kept_is_an_error()
    {
        var (client, _) = With(_ => NoNetwork(), onThePhone: true);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetShowAsync(cacheForOffline: true));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetShowAsync());
        Assert.Empty(phone.Responses);
    }

    [Fact]
    public async Task On_the_phone_an_answer_of_nothing_is_kept_too_and_served_offline_as_nothing()
    {
        var offline = false;
        var (client, _) = With(_ => offline ? NoNetwork() : new HttpResponseMessage(HttpStatusCode.NotFound), onThePhone: true);
        Assert.Null(await client.GetShowAsync(cacheForOffline: true));

        offline = true;

        Assert.Null(await client.GetShowAsync(cacheForOffline: true));
        Assert.True(connection.IsOffline);
    }

    [Fact]
    public async Task A_service_that_answers_with_an_error_is_not_taken_for_being_offline()
    {
        var down = false;
        var (client, _) = With(_ => down ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Friends, onThePhone: true);
        await client.GetShowAsync(cacheForOffline: true);

        down = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetShowAsync(cacheForOffline: true));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.RenameAsync("Friends", queueIfOffline: true));
        Assert.False(connection.IsOffline);
        Assert.Empty(phone.Queue);
    }

    [Fact]
    public async Task On_the_phone_a_change_made_offline_is_queued_as_it_was_to_be_sent()
    {
        var (client, _) = With(_ => NoNetwork(), onThePhone: true);

        Assert.Null(await client.RenameAsync("Friends", queueIfOffline: true));

        var queued = Assert.Single(phone.Queue);
        Assert.Equal(("catalog", "PUT", "api/v1/shows/1", """{"title":"Friends"}"""), (queued.Client, queued.Method, queued.Url, queued.Body));
        Assert.True(connection.IsOffline);
        // One that isn't to be queued fails, as on the web.
        await Assert.ThrowsAsync<HttpRequestException>(() => client.RenameAsync("Friends"));
        Assert.Single(phone.Queue);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "PUT", Replayed.Done)]
    // Taking away what is already gone is done; a change to what is gone was refused.
    [InlineData(HttpStatusCode.NotFound, "DELETE", Replayed.Done)]
    [InlineData(HttpStatusCode.NotFound, "PUT", Replayed.Refused)]
    [InlineData(HttpStatusCode.Conflict, "PUT", Replayed.Refused)]
    // Kept for the next try.
    [InlineData(HttpStatusCode.TooManyRequests, "PUT", Replayed.Later)]
    [InlineData(HttpStatusCode.RequestTimeout, "PUT", Replayed.Later)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "PUT", Replayed.Later)]
    public async Task A_queued_change_replayed_is_done_refused_or_kept_for_later(HttpStatusCode status, string method, Replayed outcome)
    {
        var (client, http) = With(_ => new HttpResponseMessage(status));
        var pending = new PendingRequest("catalog", method, "api/v1/shows/1", """{"title":"Friends"}""", DateTimeOffset.UtcNow);

        Assert.Equal(outcome, await client.ReplayAsync(pending, Ct));
        Assert.Equal((new HttpMethod(method), """{"title":"Friends"}""", "catalog"), (http.Requests[0].Method, http.Requests[0].Body, http.Names[0]));
    }

    [Fact]
    public async Task On_the_phone_a_read_that_keeps_nothing_still_says_the_app_is_offline()
    {
        var (client, _) = With(_ => NoNetwork(), onThePhone: true);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetShowAsync());

        Assert.True(connection.IsOffline);
    }

    [Fact]
    public async Task Each_change_queued_adds_to_the_count_of_those_waiting()
    {
        var (client, _) = With(_ => NoNetwork(), onThePhone: true);

        await client.RenameAsync("Friends", queueIfOffline: true);
        await client.RenameAsync("Frasier", queueIfOffline: true);

        Assert.Equal(2, connection.Pending);
    }

    [Fact]
    public async Task A_queued_change_replayed_after_the_session_ended_asks_for_sign_in()
    {
        var (client, _) = With(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await Assert.ThrowsAsync<SignInRequiredException>(() =>
            client.ReplayAsync(new PendingRequest("catalog", "DELETE", "api/v1/shows/1", null, DateTimeOffset.UtcNow), Ct));
    }
}
