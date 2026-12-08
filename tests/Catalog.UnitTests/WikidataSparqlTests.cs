using System.Net;
using Catalog.SyncWorker.Providers;
using Catalog.SyncWorker.Providers.Wikidata;
using Microsoft.Extensions.Time.Testing;

namespace Catalog.UnitTests;

/// <summary>
/// The Wikidata client's two lanes and its 429 cool-off: a person's request goes
/// before background queries already waiting, and fails at once while Wikimedia has asked everyone to wait.
/// </summary>
public class WikidataSparqlTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Empty = """{"results":{"bindings":[]}}""";
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task A_waiting_interactive_query_goes_before_waiting_background_ones()
    {
        var first = new TaskCompletionSource();
        var order = new List<string>();
        var handler = new Handler(async query =>
        {
            lock (order) order.Add(query);
            if (query == "A") await first.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Empty) };
        });
        var sparql = new WikidataSparql(new Factory(handler), time);

        var a = Task.Run(() => sparql.QueryAsync("A", Ct));
        await Until(() => Count(order) == 1, "A reaches Wikimedia");
        // B, then C, each queued behind A before the next thing happens: waited for, not slept for.
        var b = Task.Run(() => sparql.QueryAsync("B", Ct));
        await Until(() => sparql.Waiting == 1, "B is waiting");
        var c = Task.Run(() =>
        {
            using var lane = ProviderCaller.Begin("search-import", ProviderLane.Interactive);
            return sparql.QueryAsync("C", Ct);
        });
        await Until(() => sparql.Waiting == 2, "C is waiting");
        first.SetResult();

        // Each query waits a second after the one before, on the fake clock.
        while (!Task.WhenAll(a, b, c).IsCompleted)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, Ct);
        }
        // A query that failed says so here, before the order is looked at.
        await Task.WhenAll(a, b, c);
        Assert.Equal(["A", "C", "B"], order);
    }

    [Fact]
    public async Task While_wikimedia_asks_to_wait_a_persons_query_fails_at_once()
    {
        var calls = 0;
        var handler = new Handler(_ =>
        {
            Interlocked.Increment(ref calls);
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
            return Task.FromResult(busy);
        });
        var sparql = new WikidataSparql(new Factory(handler), time);
        using var lane = ProviderCaller.Begin("history-import", ProviderLane.Interactive);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("A", Ct));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("B", Ct));
        Assert.Equal(1, calls);
    }

    // --- What is sent and what comes back -----------------------------------------------------------------------------

    [Fact]
    public async Task A_query_is_posted_as_a_form_asking_for_json_results()
    {
        var wikimedia = new Scripted(time, () => Ok(Empty));
        var sparql = new WikidataSparql(wikimedia, time);

        await sparql.QueryAsync("SELECT ?item WHERE { ?item wdt:P31 wd:Q5398426 } # 100% & more", Ct);

        var asked = Assert.Single(wikimedia.Asked);
        Assert.Equal((HttpMethod.Post, "https://query.wikidata.org/sparql"), (asked.Method, asked.Address));
        Assert.Equal("application/sparql-results+json", asked.Accept);
        Assert.Equal("application/x-www-form-urlencoded", asked.ContentType);
        // Whole, whatever characters it holds.
        Assert.Equal("SELECT ?item WHERE { ?item wdt:P31 wd:Q5398426 } # 100% & more", asked.Query);
    }

    [Fact]
    public async Task Each_row_is_its_variables_values_as_text_without_the_ones_wikidata_left_unbound()
    {
        var sparql = new WikidataSparql(new Scripted(time, () => Ok("""
            {
              "head": { "vars": ["item", "label", "sl"] },
              "results": { "bindings": [
                { "item": { "type": "uri", "value": "http://www.wikidata.org/entity/Q1079" },
                  "label": { "xml:lang": "en", "type": "literal", "value": "Breaking Bad" },
                  "sl": { "datatype": "http://www.w3.org/2001/XMLSchema#integer", "type": "literal", "value": "104" } },
                { "item": { "type": "uri", "value": "http://www.wikidata.org/entity/Q23572" } }
              ] }
            }
            """)), time);

        var rows = await sparql.QueryAsync("A", Ct);

        Assert.Equal(2, rows.Count);
        Assert.Equal(("http://www.wikidata.org/entity/Q1079", "Breaking Bad", "104"), (rows[0]["item"], rows[0]["label"], rows[0]["sl"]));
        Assert.Equal(["item"], rows[1].Keys);
    }

    [Fact]
    public async Task A_404_reads_as_no_rows()
    {
        var sparql = new WikidataSparql(new Scripted(time, () => new HttpResponseMessage(HttpStatusCode.NotFound)), time);

        Assert.Empty(await sparql.QueryAsync("A", Ct));
    }

    [Theory]
    [InlineData("Breaking Bad", "\"Breaking Bad\"")]
    [InlineData("Say \"Yes\"", "\"Say \\\"Yes\\\"\"")]
    [InlineData("back\\slash", "\"back\\\\slash\"")]
    [InlineData("two\r\nlines", "\"two  lines\"")]
    [InlineData("", "\"\"")]
    public void A_text_goes_into_a_query_as_one_string(string text, string literal) => Assert.Equal(literal, WikidataSparql.Literal(text));

    // --- Gently ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Queries_go_at_least_a_second_apart()
    {
        var wikimedia = new Scripted(time, () => Ok(Empty));
        var sparql = new WikidataSparql(wikimedia, time);
        await sparql.QueryAsync("A", Ct);

        var second = sparql.QueryAsync("B", Ct);
        // Nothing moves the clock, so B is still waiting its second out.
        await Task.Delay(50, Ct);
        Assert.Single(wikimedia.Asked);
        time.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Delay(50, Ct);
        Assert.Single(wikimedia.Asked);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await second;
        Assert.Equal(TimeSpan.FromSeconds(1), wikimedia.Asked[1].At - wikimedia.Asked[0].At);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_gateway_error_is_tried_once_more_five_seconds_later(HttpStatusCode status)
    {
        var wikimedia = new Scripted(time, () => new HttpResponseMessage(status), () => Ok(OneRow));
        var sparql = new WikidataSparql(wikimedia, time);

        var rows = await Finished(sparql.QueryAsync("A", Ct));

        Assert.Single(rows);
        Assert.Equal(2, wikimedia.Asked.Count);
        Assert.True(wikimedia.Asked[1].At - wikimedia.Asked[0].At >= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_second_gateway_error_is_given_up_on()
    {
        var wikimedia = new Scripted(time, () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var sparql = new WikidataSparql(wikimedia, time);

        var failed = await Assert.ThrowsAsync<HttpRequestException>(() => Finished(sparql.QueryAsync("A", Ct)));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(2, wikimedia.Asked.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Any_other_error_is_given_at_once_and_the_next_query_still_goes(HttpStatusCode status)
    {
        var wikimedia = new Scripted(time, () => new HttpResponseMessage(status), () => Ok(OneRow));
        var sparql = new WikidataSparql(wikimedia, time);

        var failed = await Assert.ThrowsAsync<HttpRequestException>(() => Finished(sparql.QueryAsync("A", Ct)));

        Assert.Equal(status, failed.StatusCode);
        Assert.Single(wikimedia.Asked);
        // The failure gave the slot back.
        Assert.Single(await Finished(sparql.QueryAsync("B", Ct)));
    }

    [Fact]
    public async Task A_request_that_times_out_is_a_failed_request_not_a_cancellation()
    {
        // What HttpClient throws when its own timeout passes: a cancellation the caller never asked for. Taken for the
        // caller's, it would end the sync loop it came up through.
        var wikimedia = new Scripted(time,
            () => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 70 seconds elapsing.", new TimeoutException()),
            () => Ok(OneRow));
        var sparql = new WikidataSparql(wikimedia, time);

        var failed = await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("A", Ct));

        Assert.Equal(HttpStatusCode.RequestTimeout, failed.StatusCode);
        Assert.IsType<TaskCanceledException>(failed.InnerException);
        // The slot is free again for the next query.
        Assert.Single(await Finished(sparql.QueryAsync("B", Ct)));
    }

    [Fact]
    public async Task A_caller_that_gives_up_mid_request_is_cancelled_and_the_next_query_still_goes()
    {
        using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async query =>
        {
            if (query == "A")
            {
                reached.SetResult();
                await Task.Delay(Timeout.Infinite, gaveUp.Token);
            }
            return Ok(Empty);
        });
        var sparql = new WikidataSparql(new Factory(handler), time);

        var a = sparql.QueryAsync("A", gaveUp.Token);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await gaveUp.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.Empty(await Finished(sparql.QueryAsync("B", Ct)));
    }

    // --- When Wikimedia says to wait ------------------------------------------------------------------------------------

    [Fact]
    public async Task Background_work_waits_a_429_out_and_asks_again()
    {
        var wikimedia = new Scripted(time, () => Busy(TimeSpan.FromSeconds(30)), () => Ok(OneRow));
        var sparql = new WikidataSparql(wikimedia, time);

        var rows = await Finished(sparql.QueryAsync("A", Ct));

        Assert.Single(rows);
        Assert.Equal(2, wikimedia.Asked.Count);
        Assert.True(wikimedia.Asked[1].At - wikimedia.Asked[0].At >= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_second_429_in_a_row_is_given_up_on()
    {
        var wikimedia = new Scripted(time, () => Busy(TimeSpan.FromSeconds(10)));
        var sparql = new WikidataSparql(wikimedia, time);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => Finished(sparql.QueryAsync("A", Ct)));

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(2, wikimedia.Asked.Count);
    }

    [Fact]
    public async Task A_wait_of_over_a_minute_isnt_waited_out_until_under_a_minute_of_it_is_left()
    {
        var wikimedia = new Scripted(time, () => Busy(TimeSpan.FromMinutes(2)), () => Ok(OneRow));
        var sparql = new WikidataSparql(wikimedia, time);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("A", Ct));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Contains("retry after 120 s", refused.Message);
        // The next background query isn't sent either: Wikimedia asked everyone to stay away.
        await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("B", Ct));
        Assert.Single(wikimedia.Asked);

        time.Advance(TimeSpan.FromSeconds(70));
        Assert.Single(await Finished(sparql.QueryAsync("C", Ct)));
        Assert.True(wikimedia.Asked[1].At - wikimedia.Asked[0].At >= TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task A_429_that_doesnt_say_how_long_holds_everyone_off_for_a_minute()
    {
        var wikimedia = new Scripted(time, () => new HttpResponseMessage(HttpStatusCode.TooManyRequests), () => Ok(OneRow));
        var sparql = new WikidataSparql(wikimedia, time);
        using var lane = ProviderCaller.Begin("search-import", ProviderLane.Interactive);

        await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("A", Ct));
        time.Advance(TimeSpan.FromSeconds(59));
        await Assert.ThrowsAsync<HttpRequestException>(() => sparql.QueryAsync("B", Ct));
        Assert.Single(wikimedia.Asked);

        // The minute has passed: a person's query goes again.
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Single(await sparql.QueryAsync("C", Ct));
    }

    [Fact]
    public async Task A_waiting_query_that_is_cancelled_doesnt_hold_up_the_ones_behind_it()
    {
        var first = new TaskCompletionSource();
        var reached = 0;
        var handler = new Handler(async query =>
        {
            Interlocked.Increment(ref reached);
            if (query == "A") await first.Task;
            return Ok(Empty);
        });
        var sparql = new WikidataSparql(new Factory(handler), time);
        using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var a = Task.Run(() => sparql.QueryAsync("A", Ct));
        await Until(() => Volatile.Read(ref reached) == 1, "A reaches Wikimedia");
        var b = Task.Run(() => sparql.QueryAsync("B", gaveUp.Token));
        await Until(() => sparql.Waiting == 1, "B is waiting");
        var c = Task.Run(() => sparql.QueryAsync("C", Ct));
        await Until(() => sparql.Waiting == 2, "C is waiting");

        await gaveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        first.SetResult();

        await Finished(Task.WhenAll(a, c));
        // B never went.
        Assert.Equal(2, reached);
    }

    // --- Wikipedia's summaries ------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_articles_lead_is_asked_for_by_its_title()
    {
        var wikimedia = new Scripted(time, () => Ok("""{"title":"Breaking Bad","extract":"Breaking Bad is an American crime drama."}"""));
        var sparql = new WikidataSparql(wikimedia, time);

        var lead = await sparql.WikipediaSummaryAsync("https://en.wikipedia.org/wiki/Breaking_Bad", Ct);

        Assert.Equal("Breaking Bad is an American crime drama.", lead);
        var asked = Assert.Single(wikimedia.Asked);
        Assert.Equal((HttpMethod.Get, "https://en.wikipedia.org/api/rest_v1/page/summary/Breaking_Bad"), (asked.Method, asked.Address));
    }

    [Theory]
    // A slash, an accent already percent-encoded, a question mark and an ampersand: each stays inside the title.
    [InlineData("https://en.wikipedia.org/wiki/20/20_(American_TV_program)", "20%2F20_%28American_TV_program%29")]
    [InlineData("https://en.wikipedia.org/wiki/Les_Revenants_(s%C3%A9rie)", "Les_Revenants_%28s%C3%A9rie%29")]
    [InlineData("https://en.wikipedia.org/wiki/Who_Do_You_Think_You_Are%3F", "Who_Do_You_Think_You_Are%3F")]
    [InlineData("https://en.wikipedia.org/wiki/Law_%26_Order", "Law_%26_Order")]
    public async Task A_title_is_one_path_segment_whatever_it_holds(string article, string segment)
    {
        var wikimedia = new Scripted(time, () => Ok("""{"extract":"x"}"""));
        var sparql = new WikidataSparql(wikimedia, time);

        await sparql.WikipediaSummaryAsync(article, Ct);

        Assert.Equal("https://en.wikipedia.org/api/rest_v1/page/summary/" + segment, Assert.Single(wikimedia.Asked).Address);
    }

    [Fact]
    public async Task An_article_wikipedia_doesnt_have_or_has_no_lead_for_has_no_summary()
    {
        var wikimedia = new Scripted(time, () => new HttpResponseMessage(HttpStatusCode.NotFound), () => Ok("""{"title":"Breaking Bad"}"""));
        var sparql = new WikidataSparql(wikimedia, time);

        Assert.Null(await Finished(sparql.WikipediaSummaryAsync("https://en.wikipedia.org/wiki/Breaking_Bad", Ct)));
        Assert.Null(await Finished(sparql.WikipediaSummaryAsync("https://en.wikipedia.org/wiki/Breaking_Bad", Ct)));
    }

    [Fact]
    public async Task An_address_that_isnt_an_articles_asks_wikipedia_nothing()
    {
        var wikimedia = new Scripted(time, () => Ok("""{"extract":"x"}"""));
        var sparql = new WikidataSparql(wikimedia, time);

        Assert.Null(await sparql.WikipediaSummaryAsync("https://en.wikipedia.org/w/index.php?title=Breaking_Bad", Ct));
        Assert.Empty(wikimedia.Asked);
    }

    private const string OneRow = """{"results":{"bindings":[{"item":{"type":"uri","value":"http://www.wikidata.org/entity/Q1079"}}]}}""";

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static HttpResponseMessage Busy(TimeSpan retryAfter)
    {
        var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        busy.Headers.RetryAfter = new(retryAfter);
        return busy;
    }

    /// <summary>
    /// The outcome of a call that waits on the clock: the clock is moved on a second at a time until it's done.
    /// </summary>
    private async Task<T> Finished<T>(Task<T> task)
    {
        await Finished((Task)task);
        return await task;
    }

    private async Task Finished(Task task)
    {
        for (var i = 0; i < 2000 && !task.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, Ct);
        }
        Assert.True(task.IsCompleted, "Timed out waiting for the call to finish.");
        await task;
    }

    /// <summary>
    /// Waits for <paramref name="condition"/>, and fails the test by name when it hasn't come true in ten seconds.
    /// </summary>
    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(10, Ct);
        Assert.True(condition(), $"Timed out waiting until {what}.");
    }

    // The handler adds to the list from other threads, under its lock.
    private static int Count(List<string> order)
    {
        lock (order) return order.Count;
    }

    private sealed class Handler(Func<string, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            return await answer(WebUtility.UrlDecode(body["query=".Length..]));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>
    /// Wikimedia answering by turn: the first request gets the first answer, the next the second, and the last answer
    /// goes on being given. It keeps what each request was and when, by the test's clock.
    /// </summary>
    private sealed class Scripted(FakeTimeProvider time, params Func<HttpResponseMessage>[] answers) : HttpMessageHandler, IHttpClientFactory
    {
        private readonly List<(DateTimeOffset At, HttpMethod Method, string Address, string? Accept, string? ContentType, string? Query)> asked = [];

        public IReadOnlyList<(DateTimeOffset At, HttpMethod Method, string Address, string? Accept, string? ContentType, string? Query)> Asked
        {
            get
            {
                lock (asked) return [.. asked];
            }
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            int turn;
            lock (asked)
            {
                turn = asked.Count;
                asked.Add((time.GetUtcNow(), request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Accept.SingleOrDefault()?.MediaType,
                    request.Content?.Headers.ContentType?.MediaType, body is null ? null : WebUtility.UrlDecode(body["query=".Length..])));
            }
            return answers[Math.Min(turn, answers.Length - 1)]();
        }
    }
}
