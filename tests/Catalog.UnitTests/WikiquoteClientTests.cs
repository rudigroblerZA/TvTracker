using System.Net;
using Catalog.SyncWorker.Quotes;
using TvTracker.Tests;

namespace Catalog.UnitTests;

/// <summary>
/// Finding shows' Wikiquote pages and reading their wikitext, with Wikimedia stood in for.
/// </summary>
public class WikiquoteClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Binding(string tvmaze, string page) =>
        $$$"""{"tvmaze":{"value":"{{{tvmaze}}}"},"page":{"value":"https://en.wikiquote.org/wiki/{{{page}}}"}}""";

    private static HttpResponseMessage Bindings(params string[] rows) =>
        StandInHttp.Json($$$"""{"results":{"bindings":[{{{string.Join(',', rows)}}}]}}""");

    [Fact]
    public async Task Pages_are_asked_for_by_tvmaze_id_and_named_as_wikiquote_titles_them()
    {
        var http = new StandInHttp(_ => Bindings(Binding("431", "Friends_(TV_series)"), Binding("82", "Caf%C3%A9_Society")));

        var pages = await new WikiquoteClient(http).FindPagesAsync(["431", "82", "9999"], Ct);

        Assert.Equal(new Dictionary<string, string> { ["431"] = "Friends (TV series)", ["82"] = "Café Society" }, pages);
        var asked = Assert.Single(http.Requests);
        Assert.Equal((HttpMethod.Post, "https://query.wikidata.org/sparql"), (asked.Method, asked.Url.ToString()));
        var query = Uri.UnescapeDataString(asked.Body.Replace('+', ' '));
        Assert.Contains("""VALUES ?tvmaze { "431" "82" "9999" }""", query);
        Assert.Equal([WikiquoteClient.HttpClientName], http.Names);
    }

    [Fact]
    public async Task Of_two_pages_for_one_show_the_first_is_kept()
    {
        var http = new StandInHttp(_ => Bindings(Binding("431", "Friends_(TV_series)"), Binding("431", "Friends_(franchise)")));

        var pages = await new WikiquoteClient(http).FindPagesAsync(["431"], Ct);

        Assert.Equal("Friends (TV series)", Assert.Single(pages).Value);
    }

    [Fact]
    public async Task A_pages_wikitext_is_read_raw()
    {
        var http = new StandInHttp(_ => StandInHttp.Page("== Season 1 ==\n'''Joey''': How you doin'?", "text/x-wiki"));

        var text = await new WikiquoteClient(http).GetWikitextAsync("Friends (TV series)", Ct);

        Assert.StartsWith("== Season 1 ==", text);
        Assert.Contains("action=raw", Assert.Single(http.Requests).Url.Query);
    }

    [Fact]
    public async Task A_page_that_doesnt_exist_has_no_wikitext()
    {
        var http = new StandInHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.Null(await new WikiquoteClient(http).GetWikitextAsync("No such show", Ct));
    }

    [Fact]
    public async Task One_redirect_is_followed_to_the_page_it_names()
    {
        var http = new StandInHttp(asked => Uri.UnescapeDataString(asked.Url.Query).Contains("TV", StringComparison.Ordinal)
            ? StandInHttp.Page("The wikitext.", "text/x-wiki")
            : StandInHttp.Page("#REDIRECT [[Friends (TV series)#Season 1|Friends]]", "text/x-wiki"));

        var text = await new WikiquoteClient(http).GetWikitextAsync("Friends", Ct);

        Assert.Equal("The wikitext.", text);
        Assert.Equal(2, http.Requests.Count);
        // The page the redirect names, without its section or label.
        Assert.DoesNotContain("Season", Uri.UnescapeDataString(http.Requests[1].Url.Query));
    }

    [Fact]
    public async Task A_redirect_to_a_redirect_is_not_chased()
    {
        var http = new StandInHttp(_ => StandInHttp.Page("#redirect [[Somewhere else]]", "text/x-wiki"));

        Assert.Null(await new WikiquoteClient(http).GetWikitextAsync("Friends", Ct));
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task Too_many_requests_is_thrown_for_the_caller_to_wait_out_with_how_long_was_asked()
    {
        var http = new StandInHttp(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(42)) } });
        var client = new WikiquoteClient(http);

        var onPage = await Assert.ThrowsAsync<WikimediaBusyException>(() => client.GetWikitextAsync("Friends", Ct));
        var onLookup = await Assert.ThrowsAsync<WikimediaBusyException>(() => client.FindPagesAsync(["431"], Ct));

        Assert.Equal((TimeSpan.FromSeconds(42), TimeSpan.FromSeconds(42)), (onPage.RetryAfter, onLookup.RetryAfter));
    }

    [Fact]
    public async Task Any_other_failure_is_an_error()
    {
        var http = new StandInHttp(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<HttpRequestException>(() => new WikiquoteClient(http).GetWikitextAsync("Friends", Ct));
    }
}
