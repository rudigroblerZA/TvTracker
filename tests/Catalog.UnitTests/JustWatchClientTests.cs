using System.Net;
using System.Text;
using Catalog.SyncWorker.JustWatch;
using Microsoft.Extensions.Options;

namespace Catalog.UnitTests;

/// <summary>
/// The JustWatch client against canned answers: what it asks for, how it reads an answer, and what each kind of
/// refusal becomes.
/// </summary>
public sealed class JustWatchClientTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeJustWatch justWatch = new();
    private readonly HttpClient http;
    private readonly JustWatchClient client;

    public JustWatchClientTests()
    {
        http = new HttpClient(justWatch) { BaseAddress = new Uri("https://justwatch.test/contentpartner/") };
        client = new JustWatchClient(http, Options.Create(new JustWatchOptions { Token = "a+b=c d" }));
    }

    public void Dispose()
    {
        http.Dispose();
        justWatch.Dispose();
    }

    /// <summary>
    /// JustWatch, as far as these tests go: one answer for whatever is asked, and what was asked.
    /// </summary>
    private sealed class FakeJustWatch : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = "[]";

        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task A_show_is_asked_for_by_imdb_id_in_a_locale_with_the_token()
    {
        justWatch.Body = """
            {
              "title": "Breaking Bad", "original_title": "Breaking Bad", "original_release_year": 2008, "full_path": "/us/tv-show/breaking-bad",
              "offers": [
                { "monetization_type": "flatrate", "provider_id": 8, "urls": { "standard_web": "https://click.justwatch.com/a?r=x", "raw_web": "https://www.netflix.com/title/70143836" } },
                { "monetization_type": "buy", "provider_id": 2, "urls": null }
              ]
            }
            """;

        var title = await client.ShowByImdbAsync("en_US", "tt0903747", Ct);

        // The token is escaped, as anything in a query string must be.
        Assert.Equal(["/contentpartner/v2/content/offers/object_type/show/id_type/imdb/locale/en_US?id=tt0903747&token=a%2Bb%3Dc%20d"], justWatch.Requests);
        Assert.NotNull(title);
        Assert.Equal(("Breaking Bad", 2008, "/us/tv-show/breaking-bad"), (title.Title, title.OriginalReleaseYear, title.FullPath));
        Assert.Equal([("flatrate", 8L, "https://click.justwatch.com/a?r=x"), ("buy", 2L, null)],
            title.Offers!.Select(o => (o.MonetizationType, o.ProviderId, o.Urls?.StandardWeb)));
    }

    [Fact]
    public async Task A_title_goes_into_the_query_whole_whatever_it_holds()
    {
        justWatch.Body = "{}";

        await client.ShowByTitleAsync("en_GB", "Law & Order: SVU?", 1999, Ct);

        Assert.Equal(["/contentpartner/v2/content/offers/object_type/show/locale/en_GB?title=Law%20%26%20Order%3A%20SVU%3F&release_year=1999&token=a%2Bb%3Dc%20d"],
            justWatch.Requests);
    }

    [Fact]
    public async Task Countries_and_a_locales_services_are_read_as_lists()
    {
        justWatch.Body = """[{ "full_locale": "en_US", "status": "active" }, { "full_locale": "de_DE", "status": null }]""";
        Assert.Equal([new JustWatchCountry("en_US", "active"), new JustWatchCountry("de_DE", null)], await client.CountriesAsync(Ct));

        justWatch.Body = """[{ "id": 8, "clear_name": "Netflix" }, { "id": 9, "clear_name": null }]""";
        Assert.Equal([new JustWatchProvider(8, "Netflix"), new JustWatchProvider(9, null)], await client.ProvidersAsync("en_US", Ct));

        Assert.Equal(["/contentpartner/v2/content/countries?token=a%2Bb%3Dc%20d", "/contentpartner/v2/content/providers/all/locale/en_US?token=a%2Bb%3Dc%20d"],
            justWatch.Requests);
    }

    [Fact]
    public async Task What_justwatch_doesnt_have_is_nothing_not_a_failure()
    {
        justWatch.Status = HttpStatusCode.NotFound;

        Assert.Null(await client.ShowByImdbAsync("en_US", "tt0000000", Ct));
        Assert.Null(await client.ShowByTitleAsync("en_US", "No Such Show", 2020, Ct));
        Assert.Empty(await client.CountriesAsync(Ct));
        Assert.Empty(await client.ProvidersAsync("en_US", Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_token_is_told_apart_from_any_other_failure(HttpStatusCode status)
    {
        justWatch.Status = status;

        var refused = await Assert.ThrowsAsync<JustWatchRefusedException>(() => client.ShowByImdbAsync("en_US", "tt0903747", Ct));

        // The message is logged, so it says the status and never the token.
        Assert.Contains($"({(int)status})", refused.Message);
        Assert.DoesNotContain("a+b", refused.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Any_other_error_is_a_failed_request(HttpStatusCode status)
    {
        justWatch.Status = status;

        var failed = await Assert.ThrowsAsync<HttpRequestException>(() => client.CountriesAsync(Ct));

        Assert.Equal(status, failed.StatusCode);
    }
}
